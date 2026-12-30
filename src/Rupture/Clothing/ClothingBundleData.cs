using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace Rupture.Clothing
{
    // No Unity calls or file writes: discovery and rewriting run on a loading worker.
    internal sealed class ClothingBundleSource
    {
        internal string Key, Path;
        internal string[] Dependencies = Array.Empty<string>();
    }

    internal sealed class ClothingMeshTarget
    {
        internal string File, Name;
        internal long PathId;
    }

    internal sealed class ClothingBundleTarget
    {
        internal ClothingBundleSource Source;
        internal string Hash;
        internal readonly List<ClothingMeshTarget> Meshes = new List<ClothingMeshTarget>();
    }

    internal sealed class ClothingBundlePlan
    {
        internal readonly Dictionary<string, ClothingBundleTarget> Targets = new Dictionary<string, ClothingBundleTarget>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Diagnostics = new List<string>();
        internal readonly Dictionary<string, ClothingBundleSource> MeshBundles = new Dictionary<string, ClothingBundleSource>(StringComparer.OrdinalIgnoreCase);
        internal int Garments, ReadableMeshes;

        internal static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static ClothingBundlePlan Discover(IEnumerable<string> roots, IDictionary<string, ClothingBundleSource> sources,
            Action<int, int, string> progress = null, CancellationToken cancellation = default)
        {
            var plan = new ClothingBundlePlan();
            var keys = roots.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var discoveries = new List<ClothingBundleReader.MeshReference>[keys.Length];
            var failures = new string[keys.Length];
            int completed = 0;
            // Each reader owns its manager/streams. Bound CPU and temporary decoding memory,
            // then merge in catalog order so scheduling cannot change recovery decisions.
            Parallel.For(0, keys.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount), CancellationToken = cancellation }, index =>
            {
                try
                {
                    if (!sources.TryGetValue(keys[index], out var source)) throw new InvalidDataException("clothing bundle is absent from the loader registry");
                    using (var reader = new ClothingBundleReader(source, sources))
                        discoveries[index] = reader.FindClothingMeshes();
                }
                catch (Exception e) { failures[index] = keys[index] + ": " + e.GetType().Name + ": " + e.Message; }
                progress?.Invoke(System.Threading.Interlocked.Increment(ref completed), keys.Length, keys[index]);
            });
            for (int index = 0; index < keys.Length; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (failures[index] != null) { plan.Diagnostics.Add(failures[index]); continue; }
                // Commit discovery per garment, so an unresolved reference cannot leave a partial plan.
                foreach (var mesh in discoveries[index])
                {
                    plan.MeshBundles[mesh.Owner.Key] = mesh.Owner;
                    if (mesh.Readable) { plan.ReadableMeshes++; continue; }
                    string path = mesh.Owner.Path;
                    if (!plan.Targets.TryGetValue(path, out var target))
                        plan.Targets.Add(path, target = new ClothingBundleTarget { Source = mesh.Owner, Hash = HashFile(path) });
                    if (!target.Meshes.Any(m => m.File == mesh.File && m.PathId == mesh.PathId))
                        target.Meshes.Add(new ClothingMeshTarget { File = mesh.File, PathId = mesh.PathId, Name = mesh.Name });
                }
                plan.Garments++;
            }
            return plan;
        }

        internal static byte[] Rewrite(ClothingBundleTarget target, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (HashFile(target.Source.Path) != target.Hash) throw new InvalidDataException("bundle changed since clothing discovery");
            var manager = new AssetsManager();
            var objects = new ClothingObjectReader(manager);
            try
            {
                var bundle = LoadUnpacked(manager, target.Source.Path, cancellation);
                var entries = bundle.file.BlockAndDirInfo.DirectoryInfos;
                // Offsets of the flags to set, counted from the start of the written entries.
                var flags = new List<long>();
                foreach (var group in target.Meshes.GroupBy(m => m.File))
                {
                    int index = bundle.file.GetFileIndex(group.Key);
                    if (index < 0) throw new InvalidDataException("owning serialized file is missing");
                    var file = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    long entryStart = 0;
                    for (int i = 0; i < index; i++) entryStart += entries[i].DecompressedSize;
                    foreach (var mesh in group)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var info = file.file.GetAssetInfo(mesh.PathId);
                        if (info == null || info.TypeId != (int)AssetClassID.Mesh) throw new InvalidDataException("mesh identity no longer matches");
                        objects.ReadReadability(file, info, out string name, out bool readable, out long position);
                        if (name != mesh.Name) throw new InvalidDataException("mesh name changed at the identified object");
                        if (!readable) flags.Add(entryStart + position);
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                // Setting the flag in the copied bytes leaves every other byte of the entries as it was, by construction.
                long dataLength = entries.Sum(entry => entry.DecompressedSize);
                byte[] bytes = Write(bundle.file, dataLength);
                foreach (long flag in flags)
                {
                    long position = bytes.Length - dataLength + flag;
                    if (bytes[position] != 0) throw new InvalidDataException("the readability flag is not where the type tree puts it");
                    bytes[position] = 1;
                }
                return bytes;
            }
            finally { manager.UnloadAll(true); }
        }

        /// <summary>Writes the uncompressed bundle into one array of exactly its size.</summary>
        private static byte[] Write(AssetBundleFile file, long dataLength)
        {
            // Everything AssetBundleFile.Write puts in front of the entries, measured by writing it once.
            var header = new AssetsFileWriter(new MemoryStream());
            file.Header.Write(header);
            if (file.Header.Version >= 7) header.Align16();
            new AssetBundleBlockAndDirInfo { BlockInfos = new[] { new AssetBundleBlockInfo() }, DirectoryInfos = file.BlockAndDirInfo.DirectoryInfos }.Write(header);
            if ((file.Header.FileStreamHeader.Flags & AssetBundleFSHeaderFlags.BlockInfoNeedPaddingAtStart) != 0) header.Align16();

            var output = new MemoryStream(checked((int)(header.Position + dataLength)));
            file.Write(new AssetsFileWriter(output));
            return output.Length == output.Capacity ? output.GetBuffer() : output.ToArray();
        }

        internal static BundleFileInstance LoadUnpacked(AssetsManager manager, string path, CancellationToken cancellation = default)
        {
            var bundle = manager.LoadBundleFile(path, false);
            ClothingBundleDecompression.Unpack(bundle, cancellation);
            return bundle;
        }
    }

    /// <summary>
    /// Deserializes objects with templates built once per type. <see cref="AssetsManager.GetBaseField(AssetsFileInstance, AssetFileInfo, AssetReadFlags)"/>
    /// builds them per object and decodes the type's whole name table twice for every field.
    /// </summary>
    internal sealed class ClothingObjectReader
    {
        private const uint AlignFlag = 0x4000;
        private readonly AssetsManager _manager;
        private readonly Dictionary<TypeTreeType, AssetTypeTemplateField> _templates = new Dictionary<TypeTreeType, AssetTypeTemplateField>();

        internal ClothingObjectReader(AssetsManager manager)
        {
            _manager = manager;
            manager.UseRefTypeManagerCache = true;
        }

        internal AssetTypeValueField Read(AssetsFileInstance file, AssetFileInfo info) =>
            Template(file, info).MakeValue(file.file.Reader, info.GetAbsoluteByteOffset(file.file), _manager.GetRefTypeManager(file));

        /// <summary>Reads only the name, which every named object starts with.</summary>
        internal string ReadName(AssetsFileInstance file, AssetFileInfo info)
        {
            var first = Template(file, info).Children[0];
            if (first.Name != "m_Name") throw new InvalidDataException("object does not start with its name");
            file.file.Reader.Position = info.GetAbsoluteByteOffset(file.file);
            return first.MakeValue(file.file.Reader).AsString;
        }

        /// <summary>
        /// Reads the start of a serialized mesh up to <c>m_IsReadable</c>, so its vertex and index data never become arrays.
        /// </summary>
        /// <param name="position">Offset of the flag's byte in the serialized file.</param>
        internal void ReadReadability(AssetsFileInstance file, AssetFileInfo info, out string name, out bool readable, out long position)
        {
            name = null;
            var reader = file.file.Reader;
            var template = Template(file, info);
            reader.Position = info.GetAbsoluteByteOffset(file.file);
            foreach (var child in template.Children)
            {
                position = reader.Position;
                var value = child.MakeValue(reader);
                if (child.Name == "m_Name") name = value.AsString;
                if (child.Name != "m_IsReadable" || name == null) continue;
                readable = value.AsBool;
                return;
            }
            throw new InvalidDataException("mesh type tree lacks readability or name");
        }

        internal AssetTypeTemplateField Template(AssetsFileInstance file, AssetFileInfo info)
        {
            var type = file.file.Metadata.TypeTreeEnabled
                ? file.file.Metadata.FindTypeTreeTypeByID(info.TypeId, info.GetScriptIndex(file.file)) : null;
            if (type == null || type.Nodes.Count == 0) throw new InvalidDataException("clothing object has no type tree");
            if (!_templates.TryGetValue(type, out var template))
            {
                int index = 0;
                _templates.Add(type, template = Build(type, type.StringBufferBytes, ref index));
            }
            return template;
        }

        /// <summary>
        /// Same result as <see cref="AssetTypeTemplateField.FromTypeTree"/>. Leaves <paramref name="index"/> behind the node's last descendant.
        /// </summary>
        private static AssetTypeTemplateField Build(TypeTreeType type, byte[] names, ref int index)
        {
            var node = type.Nodes[index++];
            var field = new AssetTypeTemplateField { Name = node.GetNameString(names), Type = node.GetTypeString(names) };
            field.ValueType = AssetTypeValueField.GetValueTypeByTypeName(field.Type);
            field.HasValue = field.ValueType != AssetValueType.None;
            field.IsArray = (node.TypeFlags & TypeTreeNodeFlags.Array) != 0;
            field.IsAligned = (node.MetaFlags & AlignFlag) != 0;
            int children = 0;
            for (int i = index; i < type.Nodes.Count && type.Nodes[i].Level > node.Level; i++)
                if (type.Nodes[i].Level == node.Level + 1) children++;
            field.Children = new List<AssetTypeTemplateField>(children);
            while (index < type.Nodes.Count && type.Nodes[index].Level > node.Level) field.Children.Add(Build(type, names, ref index));
            if (field.ValueType == AssetValueType.String && !field.Children[0].IsArray && field.Children[0].ValueType != AssetValueType.None)
            {
                field.Type = field.Children[0].Type;
                field.ValueType = field.Children[0].ValueType;
                field.Children.Clear();
            }
            if (field.IsArray) field.ValueType = field.Children[1].ValueType == AssetValueType.UInt8 ? AssetValueType.ByteArray : AssetValueType.Array;
            return field;
        }
    }

    internal sealed class ClothingBundleReader : IDisposable
    {
        internal sealed class MeshReference
        {
            internal ClothingBundleSource Owner;
            internal string File, Name;
            internal long PathId;
            internal bool Readable;
        }

        private readonly AssetsManager _manager = new AssetsManager();
        private readonly ClothingObjectReader _objects;
        private readonly ClothingBundleSource _root;
        private readonly IDictionary<string, ClothingBundleSource> _sources;
        private readonly Dictionary<string, BundleFileInstance> _bundles = new Dictionary<string, BundleFileInstance>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<AssetsFileInstance, ClothingBundleSource> _owners = new Dictionary<AssetsFileInstance, ClothingBundleSource>();

        internal ClothingBundleReader(ClothingBundleSource root, IDictionary<string, ClothingBundleSource> sources)
        { _root = root; _sources = sources; _objects = new ClothingObjectReader(_manager); }

        private BundleFileInstance Bundle(ClothingBundleSource source)
        {
            if (!_bundles.TryGetValue(source.Key, out var bundle))
                // External-reference lookup needs only directory names. In particular,
                // do not LZMA-decompress every texture/shader dependency just to test its name.
                _bundles.Add(source.Key, bundle = _manager.LoadBundleFile(source.Path, false));
            return bundle;
        }

        private AssetsFileInstance FileAt(ClothingBundleSource source, int index)
        {
            var bundle = Bundle(source);
            ClothingBundleDecompression.Unpack(bundle);
            var file = _manager.LoadAssetsFileFromBundle(bundle, index, false);
            _owners[file] = source;
            return file;
        }

        private IEnumerable<ClothingBundleSource> Dependencies(ClothingBundleSource source, HashSet<string> visited)
        {
            if (!visited.Add(source.Key)) yield break;
            yield return source;
            foreach (string key in source.Dependencies)
                if (_sources.TryGetValue(key, out var dependency))
                    foreach (var nested in Dependencies(dependency, visited)) yield return nested;
        }

        private Tuple<AssetsFileInstance, AssetFileInfo> Resolve(AssetsFileInstance context, AssetTypeValueField pointer)
        {
            if (pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy)
                throw new InvalidDataException("invalid clothing object reference");
            long pathId = pointer["m_PathID"].AsLong;
            int fileId = pointer["m_FileID"].AsInt;
            if (pathId == 0) throw new InvalidDataException("missing clothing object reference");
            var file = context;
            if (fileId != 0)
            {
                if (fileId < 1 || fileId > context.file.Metadata.Externals.Count) throw new InvalidDataException("external file index is out of range");
                string external = context.file.Metadata.Externals[fileId - 1].PathName.Replace('\\', '/');
                string name = external.Substring(external.LastIndexOf('/') + 1);
                file = null;
                foreach (var dependency in Dependencies(_owners[context], new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                {
                    var bundle = Bundle(dependency);
                    int index = bundle.file.GetFileIndex(name);
                    if (index < 0) continue;
                    if (file != null) throw new InvalidDataException("ambiguous external serialized file " + name);
                    file = FileAt(dependency, index);
                }
                if (file == null) throw new InvalidDataException("unresolved external serialized file " + name);
            }
            var info = file.file.GetAssetInfo(pathId);
            if (info == null) throw new InvalidDataException("referenced clothing object is absent");
            return Tuple.Create(file, info);
        }

        private Tuple<AssetsFileInstance, AssetFileInfo> SkinRenderer(AssetsFileInstance context, AssetTypeValueField pointer,
            List<Tuple<AssetsFileInstance, AssetFileInfo>> variants, int depth = 0)
        {
            if (depth > 4) throw new InvalidDataException("recursive skin reference");
            var skin = Resolve(context, pointer);
            var data = _objects.Read(skin.Item1, skin.Item2);
            if (!data["_skinnedMeshRenderer"].IsDummy) return Resolve(skin.Item1, data["_skinnedMeshRenderer"]);
            // TorsoSkin swaps meshes as armor/vest/backpack equipment changes. All three
            // are clothing even when the prefab renderer initially references only _base.
            if (!data["_skin"].IsDummy)
            {
                foreach (string variant in new[] { "_base", "_armor", "_vest" })
                    if (!data[variant].IsDummy && data[variant]["m_PathID"].AsLong != 0)
                        variants.Add(Resolve(skin.Item1, data[variant]));
                return SkinRenderer(skin.Item1, data["_skin"], variants, depth + 1);
            }
            // A head wears FaceCover instead of Base under some headgear.
            if (!data["Skin"].IsDummy && !data["Data"].IsDummy)
                foreach (string variant in new[] { "Base", "FaceCover" })
                    if (!data["Data"][variant].IsDummy && data["Data"][variant]["m_PathID"].AsLong != 0)
                        variants.Add(Resolve(skin.Item1, data["Data"][variant]));
            if (!data["Skin"].IsDummy) return SkinRenderer(skin.Item1, data["Skin"], variants, depth + 1);
            throw new InvalidDataException("unsupported LoddedSkin entry");
        }

        internal List<MeshReference> FindClothingMeshes()
        {
            var renderers = new List<Tuple<AssetsFileInstance, AssetFileInfo>>();
            var meshes = new List<Tuple<AssetsFileInstance, AssetFileInfo>>();
            var bundle = Bundle(_root);
            for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
            {
                // UnityFS directory flag 4 denotes a serialized asset file. Sniffing raw
                // .resS bytes can produce false positives for clothing texture streams.
                if ((bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags & 4) == 0) continue;
                var file = FileAt(_root, index);
                foreach (var info in file.file.GetAssetsOfType(AssetClassID.MonoBehaviour))
                {
                    var data = _objects.Read(file, info);
                    if (data["_lods"].IsDummy) continue;
                    foreach (var pointer in data["_lods"]["Array"].Children) renderers.Add(SkinRenderer(file, pointer, meshes));
                }
            }
            if (renderers.Count == 0) throw new InvalidDataException("clothing prefab has no LoddedSkin renderer references");
            var result = new List<MeshReference>();
            foreach (var renderer in renderers)
            {
                if (renderer.Item2.TypeId != (int)AssetClassID.SkinnedMeshRenderer) throw new InvalidDataException("skin references a non-skinned renderer");
                var data = _objects.Read(renderer.Item1, renderer.Item2);
                meshes.Add(Resolve(renderer.Item1, data["m_Mesh"]));
            }
            foreach (var mesh in meshes)
            {
                if (mesh.Item2.TypeId != (int)AssetClassID.Mesh) throw new InvalidDataException("renderer references a non-mesh object");
                if (!result.Any(m => m.File == mesh.Item1.name && m.PathId == mesh.Item2.PathId))
                {
                    _objects.ReadReadability(mesh.Item1, mesh.Item2, out string name, out bool readable, out _);
                    result.Add(new MeshReference { Owner = _owners[mesh.Item1], File = mesh.Item1.name,
                        PathId = mesh.Item2.PathId, Name = name, Readable = readable });
                }
            }
            return result;
        }

        public void Dispose() { _manager.UnloadAll(true); }
    }
}

