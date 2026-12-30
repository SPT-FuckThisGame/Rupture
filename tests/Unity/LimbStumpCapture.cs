#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Rupture.ClothingHarness;
using Rupture.Dismemberment.Classes.Limbs;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Cutter = Rupture.Dismemberment.Classes.Limbs.ProceduralLimbCutGeometry;

namespace Rupture.StumpCapture
{
    /// <summary>
    /// Renders close-ups of production limb stumps for visual review: real extracted EFT garments go
    /// through the production cut transaction, wound submeshes use the production LimbSeverSurface
    /// shader with EFT's own flesh/blood textures, and every shot uses the same daylight rig.
    /// Driven by scripts/Capture-LimbStumps.ps1; requires a real GPU (no -nographics).
    /// </summary>
    internal static class LimbStumpCapture
    {
        private const int ImageSize = 768;
        private const float FieldOfView = 30f;

        /// <summary>Direction the cut face is turned towards before each shot: at the camera, slightly upwards.</summary>
        private static readonly Vector3 FaceDirection = new Vector3(0f, 0.26f, -1f).normalized;

        /// <summary>One garment/limb/level combination; each produces a body-side and a gib-side stump.</summary>
        private sealed class CaseSpec
        {
            internal string Name, GarmentId, Garment;
            internal bool Leg;
            internal LimbSeverLevel Level;
            internal Color Cloth;
        }

        [Serializable] private sealed class ShotReport
        {
            public string Case, Face, View, File;
        }

        [Serializable] private sealed class CaseReport
        {
            public string Name, Garment, GarmentId, Level, EffectiveLevel, Status = "Pending", Reason;
            /// <summary>Body socket mesh size and the gib's wound submesh triangles, summed over LOD0 renderers.</summary>
            public int SocketVertices, SocketTriangles, GibWoundTriangles, FleshVertices, FlapCount, CordCount;
            public List<string> Clothing = new List<string>();
        }

        [Serializable] private sealed class Report
        {
            public string Label, UnityVersion, ColorSpace, Textures, Shader, ShaderSourceSha256;
            public uint Seed;
            public List<CaseReport> Cases = new List<CaseReport>();
            public List<ShotReport> Shots = new List<ShotReport>();
        }

        /// <summary>Per-renderer cut state while the shared production batch runs.</summary>
        private sealed class Work
        {
            internal RendererFixture Fixture;
            internal Transform Space;
            internal Mesh Source;
            internal Transform[] Bones;
            internal Cutter.ClassificationWork Classification;
            internal Cutter.Result Result;
            internal bool Eligible;
        }

        private static readonly CaseSpec[] Garments =
        {
            new CaseSpec { Name = "bare-arm", GarmentId = "b50d786ed67d7c81", Garment = "top_mannequin", Cloth = new Color(0.66f, 0.50f, 0.41f) },
            new CaseSpec { Name = "bare-leg", GarmentId = "eabe3955afb1ad42", Garment = "pants_mannequin", Leg = true, Cloth = new Color(0.66f, 0.50f, 0.41f) },
            new CaseSpec { Name = "turtleneck-arm", GarmentId = "23be4a1e5ee23f06", Garment = "bear_body (turtleneck)", Cloth = new Color(0.20f, 0.21f, 0.23f) },
            new CaseSpec { Name = "sumrak-arm", GarmentId = "1924bb9ba51e0e57", Garment = "top_bear_sumrak", Cloth = new Color(0.27f, 0.30f, 0.22f) },
            new CaseSpec { Name = "rt-pants-leg", GarmentId = "3329cd9587ad221c", Garment = "Pants_RT_1", Leg = true, Cloth = new Color(0.22f, 0.24f, 0.28f) },
        };

        /// <summary>Batch entry point (-executeMethod). Exits with a non-zero code when no stump was captured.</summary>
        public static void RunBatch()
        {
            int exitCode = 1;
            try
            {
                exitCode = Run() ? 0 : 2;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            EditorApplication.Exit(exitCode);
        }

        private static bool Run()
        {
            string fixtures = Required("RPT_STUMP_FIXTURES");
            string output = Required("RPT_STUMP_OUTPUT");
            string gameRoot = Required("RPT_STUMP_GAME_ROOT");
            uint seed = uint.Parse(Environment.GetEnvironmentVariable("RPT_STUMP_SEED") ?? "123456");
            Directory.CreateDirectory(output);
            // EFT renders in Gamma; the editor project must match before any texture is touched.
            PlayerSettings.colorSpace = ColorSpace.Gamma;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var report = new Report
            {
                Label = Path.GetFileName(output.TrimEnd('/', '\\')), UnityVersion = Application.unityVersion,
                ColorSpace = QualitySettings.activeColorSpace.ToString(), Seed = seed, Shader = "Rupture/LimbSeverSurface",
                ShaderSourceSha256 = Environment.GetEnvironmentVariable("RPT_STUMP_SHADER_SHA256")
            };
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Rupture/LimbSeverSurface.shader");
            if (shader == null || !shader.isSupported) throw new InvalidOperationException("LimbSeverSurface shader did not compile");
            Material wound = new Material(shader) { name = "RPT Limb Sever Surface (capture)" };
            report.Textures = BindEftTextures(wound, gameRoot);
            wound.SetFloat("_NormalStrength", 1.15f);

            Camera camera = BuildDaylightRig(out Light sun);
            var catalog = JsonConvert.DeserializeObject<ClothingCatalog>(File.ReadAllText(Path.Combine(fixtures, "catalog.json")));
            foreach (CaseSpec garment in Garments)
            foreach (LimbSeverLevel level in new[] { LimbSeverLevel.Proximal, LimbSeverLevel.Distal })
            {
                var caseReport = new CaseReport { Name = garment.Name + "-" + level.ToString().ToLowerInvariant(),
                    Garment = garment.Garment, GarmentId = garment.GarmentId, Level = level.ToString() };
                report.Cases.Add(caseReport);
                GameObject root = new GameObject(caseReport.Name);
                try
                {
                    GarmentEntry entry = catalog.Garments.FirstOrDefault(g => g.Id == garment.GarmentId) ??
                        throw new InvalidDataException("garment fixture " + garment.GarmentId + " is not in the catalog");
                    if (!TryCut(entry, fixtures, root.transform, garment, level, seed, wound, caseReport,
                        out List<GameObject> bodyObjects, out List<GameObject> gibObjects, out Work anchorWork))
                        continue;
                    foreach (bool gib in new[] { false, true })
                    {
                        ProceduralLimbWoundGeometry.EmissionAnchor? anchor = Anchor(anchorWork, gib);
                        if (anchor == null) continue;
                        foreach (GameObject item in bodyObjects) item.SetActive(!gib);
                        foreach (GameObject item in gibObjects) item.SetActive(gib);
                        foreach (bool headOn in new[] { false, true })
                        {
                            string face = gib ? "gib" : "body";
                            string view = headOn ? "front" : "3q";
                            string file = caseReport.Name + "-" + face + "-" + view + ".png";
                            Shoot(camera, sun, root.transform, anchorWork.Space, anchor.Value, garment.Leg ? 0.125f : 0.095f, headOn,
                                Path.Combine(output, file));
                            report.Shots.Add(new ShotReport { Case = caseReport.Name, Face = face, View = view, File = file });
                        }
                    }
                    caseReport.Status = "Captured";
                }
                catch (Exception exception)
                {
                    caseReport.Status = "Failed";
                    caseReport.Reason = exception.Message;
                    Debug.LogException(exception);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(root);
                    Cutter.ResetCaches();
                }
            }
            CaptureFractures(camera, sun, wound, seed, output, report);
            File.WriteAllText(Path.Combine(output, "report.json"), JsonConvert.SerializeObject(report, Formatting.Indented));
            return report.Shots.Count > 0;
        }

        private static string Required(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value)) throw new InvalidOperationException(name + " is required");
            return value;
        }

        #region Production cut

        private static bool TryCut(GarmentEntry entry, string fixtures, Transform root, CaseSpec garment,
            LimbSeverLevel level, uint seed, Material wound, CaseReport report,
            out List<GameObject> bodyObjects, out List<GameObject> gibObjects, out Work anchorWork)
        {
            bodyObjects = new List<GameObject>();
            gibObjects = new List<GameObject>();
            anchorWork = null;
            GarmentFixture fixture = FixtureIO.Read(fixtures, entry);
            var works = new List<Work>();
            foreach (RendererFixture renderer in fixture.Renderers.Where(r => r.LodLevel == 0))
            {
                var work = new Work { Fixture = renderer };
                works.Add(work);
                Prepare(work, root, garment.Leg, level, seed);
            }
            Work[] eligible = works.Where(w => w.Eligible).ToArray();
            if (eligible.Length == 0) throw new InvalidDataException("no LOD0 renderer carries the limb palette");
            var batch = eligible.Select(w => new Cutter.BatchItem { Label = w.Fixture.Renderer,
                Classification = w.Classification, NewCutIndex = 0, LodLevel = 0, BuildDistal = true }).ToArray();
            if (!Cutter.TryBuildBatchWithRetries(batch, false, null, out _, out string failure))
                throw new InvalidOperationException("production cut failed: " + failure);
            Material cloth = new Material(Shader.Find("Standard")) { color = garment.Cloth };
            cloth.SetFloat("_Glossiness", 0.12f);
            for (int index = 0; index < eligible.Length; index++)
            {
                Work work = eligible[index];
                work.Result = batch[index].Built;
                if (!work.Result.TryMaterialize(out failure)) throw new InvalidOperationException("mesh upload failed: " + failure);
                report.EffectiveLevel = work.Result.EffectiveLevel.ToString();
                if (work.Result.BodySocket != null)
                {
                    report.SocketVertices += work.Result.BodySocket.vertexCount;
                    report.SocketTriangles += (int)(work.Result.BodySocket.GetIndexCount(0) / 3);
                }
                if (work.Result.NewDistal != null)
                    report.GibWoundTriangles += (int)(work.Result.NewDistal.GetIndexCount(work.Result.NewDistal.subMeshCount - 1) / 3);
                report.FleshVertices += work.Result.FleshVertexCount;
                report.FlapCount += work.Result.FlapCount;
                report.CordCount += work.Result.CordCount;
                if (work.Result.Clothing != null)
                    foreach (ProceduralLimbWoundGeometry.FoldDiagnostic diagnostic in work.Result.Clothing)
                        report.Clothing.Add(work.Fixture.Renderer + " " + diagnostic.Face + ": " + diagnostic.Status +
                            (string.IsNullOrEmpty(diagnostic.Reason) ? "" : " (" + diagnostic.Reason + ")"));
                if (anchorWork == null && work.Result.HasBodyStreamAnchor && work.Result.HasGibStreamAnchor) anchorWork = work;
                bodyObjects.Add(Surface(work.Space, "Retained body", work.Result.Body, cloth, wound, -1, seed, false, garment.Leg));
                bodyObjects.Add(Surface(work.Space, "Body wound", work.Result.BodySocket, cloth, wound, 0, seed, false, garment.Leg));
                if (work.Result.NewDistal != null)
                    gibObjects.Add(Surface(work.Space, "Detached limb", work.Result.NewDistal, cloth, wound,
                        work.Result.NewDistal.subMeshCount - 1, seed, true, garment.Leg));
            }
            // Unaffected companions stay on the body, as at runtime.
            foreach (Work work in works.Where(w => !w.Eligible && w.Source != null))
                bodyObjects.Add(Surface(work.Space, "Unchanged companion", work.Source, cloth, wound, -1, seed, false, garment.Leg));
            bodyObjects.RemoveAll(item => item == null);
            gibObjects.RemoveAll(item => item == null);
            if (anchorWork == null) throw new InvalidOperationException("no renderer produced both stump anchors");
            return true;
        }

        /// <summary>Mirrors the clothing harness preparation: bind-space skeleton, limb palette gate, classification capture.</summary>
        private static void Prepare(Work work, Transform root, bool leg, LimbSeverLevel level, uint seed)
        {
            RendererFixture fixture = work.Fixture;
            Transform space = NewObject(fixture.Renderer, root).transform;
            foreach (FixtureTransform local in fixture.TransformChain)
            {
                space = NewObject("Prefab transform", space).transform;
                space.localPosition = FixtureMesh.V(local.Position);
                space.localRotation = new Quaternion(local.Rotation[0], local.Rotation[1], local.Rotation[2], local.Rotation[3]);
                // Not the scale: the game sizes a skinned mesh by its skeleton, and some garments carry 0.1 here.
            }
            work.Space = space;
            if (!fixture.Readable) return;
            work.Source = fixture.Mesh.Create();
            Transform rig = NewObject("Bind-space skeleton", space).transform;
            var paths = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (string path in fixture.BonePaths.OrderBy(p => p.Length))
            {
                string current = "";
                Transform parent = rig;
                foreach (string part in path.Split('/'))
                {
                    current = current.Length == 0 ? part : current + "/" + part;
                    if (!paths.TryGetValue(current, out Transform bone)) paths[current] = bone = NewObject(part, parent).transform;
                    parent = bone;
                }
            }
            work.Bones = fixture.BonePaths.Select(p => paths[p]).ToArray();
            foreach (int index in Enumerable.Range(0, work.Bones.Length).OrderBy(i => fixture.BonePaths[i].Length))
                work.Bones[index].position = space.TransformPoint(work.Source.bindposes[index].inverse.MultiplyPoint3x4(Vector3.zero));
            Func<string, Transform> find = suffix => paths.Values.FirstOrDefault(t => t.name == "Base HumanL" + suffix);
            Transform start = find(leg ? "Thigh1" : "Upperarm"), joint = find(leg ? "Calf" : "Forearm1"), end = find(leg ? "Foot" : "Palm");
            if (joint == null || !work.Bones.Contains(joint) || (start == null && end == null)) return;
            var limbIndices = new HashSet<int>(Enumerable.Range(0, work.Bones.Length)
                .Where(i => work.Bones[i] == start || start != null && work.Bones[i].IsChildOf(start)));
            bool weighted = Enumerable.Range(0, fixture.Mesh.Weights.Length).Any(i =>
                Enumerable.Range(0, 4).Where(j => limbIndices.Contains(fixture.Mesh.BoneIndices[i][j])).Sum(j => fixture.Mesh.Weights[i][j]) > 0.01f);
            if (!weighted) return;
            var spec = new Cutter.CutSpec { ProximalStart = start, Joint = joint, DistalEnd = end,
                LimbRoot = level == LimbSeverLevel.Proximal ? start : joint, Level = level, IsLeg = leg, Seed = seed };
            if (!Cutter.TryCaptureClassificationWork(work.Source, work.Bones, new[] { spec }, out work.Classification, out string failure))
                throw new InvalidDataException(failure);
            work.Eligible = true;
        }

        private static ProceduralLimbWoundGeometry.EmissionAnchor? Anchor(Work work, bool gib) => gib
            ? work.Result.HasGibStreamAnchor ? work.Result.GibStreamAnchor : (ProceduralLimbWoundGeometry.EmissionAnchor?)null
            : work.Result.HasBodyStreamAnchor ? work.Result.BodyStreamAnchor : (ProceduralLimbWoundGeometry.EmissionAnchor?)null;

        /// <summary>Creates a renderer for a result mesh; <paramref name="woundSubmesh"/> -1 means all garment, int.Max all wound.</summary>
        private static GameObject Surface(Transform space, string name, Mesh mesh, Material cloth, Material wound,
            int woundSubmesh, uint seed, bool gibSide, bool leg)
        {
            if (mesh == null || mesh.vertexCount == 0) return null;
            GameObject item = NewObject(name, space);
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = item.AddComponent<MeshRenderer>();
            var materials = new Material[mesh.subMeshCount];
            bool allWound = name == "Body wound";
            for (int index = 0; index < materials.Length; index++)
                materials[index] = allWound || index == woundSubmesh ? wound : cloth;
            renderer.sharedMaterials = materials;
            for (int index = 0; index < materials.Length; index++)
                if (materials[index] == wound) ApplyVariation(renderer, index, seed, gibSide, leg);
            return item;
        }

        /// <summary>
        /// LimbSeverMaterialProvider's per-cut offset. Uses the geometry's shared function when the build has it,
        /// so capture baselines of older sources still compile and match their own runtime.
        /// </summary>
        private static Vector2 SurfaceVariationOffset(uint seed, bool gibSide)
        {
            MethodInfo shared = typeof(ProceduralLimbWoundGeometry).GetMethod("SurfaceVariationOffset",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (shared != null) return (Vector2)shared.Invoke(null, new object[] { seed, gibSide });
            uint branch = seed ^ (gibSide ? 0xB5297A4Du : 0x68E31DA4u);
            return new Vector2((branch & 0xFFFFu) / 65535f * 17f, ((branch >> 16) & 0xFFFFu) / 65535f * 17f);
        }

        /// <summary>Same per-cut offset as LimbSeverMaterialProvider.ApplyVariation.</summary>
        private static void ApplyVariation(Renderer renderer, int materialIndex, uint seed, bool gibSide, bool leg)
        {
            Vector2 offset = SurfaceVariationOffset(seed, gibSide);
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block, materialIndex);
            block.SetVector("_VariationOffset", new Vector4(offset.x, offset.y, gibSide ? 1f : 0f, leg ? 1f : 0f));
            renderer.SetPropertyBlock(block, materialIndex);
        }

        #endregion

        #region Fractures

        /// <summary>
        /// Living fracture ends: the production fracture bone primitive, assembled into mesh channels the way
        /// FractureVisual does, poking out of a skin-coloured disc.
        /// </summary>
        private static void CaptureFractures(Camera camera, Light sun, Material wound, uint seed, string output, Report report)
        {
            var caseReport = new CaseReport { Name = "fracture", Garment = "skin disc", Level = "Distal" };
            report.Cases.Add(caseReport);
            GameObject root = new GameObject("fracture");
            try
            {
                Material skin = new Material(Shader.Find("Standard")) { color = new Color(0.66f, 0.50f, 0.41f) };
                GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                disc.transform.SetParent(root.transform, false);
                disc.transform.localScale = new Vector3(0.16f, 0.002f, 0.16f);
                disc.transform.localRotation = Quaternion.FromToRotation(Vector3.up, Vector3.forward);
                disc.GetComponent<Renderer>().sharedMaterial = skin;
                // GeneratedVertex gains anatomy channels over time; read them reflectively so this fixture
                // also captures baselines built before the field existed.
                FieldInfo anatomy = typeof(ProceduralLimbWoundGeometry.GeneratedVertex).GetField("Anatomy",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                GameObject collar = NewObject("fracture collar", root.transform);
                collar.AddComponent<MeshFilter>().sharedMesh = FractureCollar(anatomy != null);
                var collarRenderer = collar.AddComponent<MeshRenderer>();
                collarRenderer.sharedMaterial = wound;
                ApplyVariation(collarRenderer, 0, seed, false, true);
                for (int bone = 0; bone < 2; bone++)
                {
                    Vector3 rootPoint = new Vector3(bone == 0 ? -0.018f : 0.02f, 0f, 0f);
                    Vector3 direction = Quaternion.Euler(bone == 0 ? -28f : 24f, bone == 0 ? 12f : -18f, 0f) * Vector3.forward;
                    ProceduralLimbWoundGeometry.Surface surface = ProceduralLimbWoundGeometry.GenerateFractureBone(true,
                        LimbSeverLevel.Distal, bone, seed + (uint)bone * 7919u, 1f, rootPoint, direction, Vector3.right, 0);
                    var mesh = new Mesh { name = "fracture bone " + bone };
                    mesh.SetVertices(surface.Vertices.Select(v => v.Position).ToList());
                    mesh.SetNormals(surface.Vertices.Select(v => v.Normal).ToList());
                    mesh.SetUVs(0, surface.Vertices.Select(v => v.Uv).ToList());
                    mesh.SetColors(surface.Vertices.Select(v => v.Mask).ToList());
                    if (anatomy != null)
                        mesh.SetUVs(3, surface.Vertices.Select(v => (Vector2)anatomy.GetValue(v)).ToList());
                    mesh.SetTriangles(surface.Triangles, 0);
                    mesh.RecalculateBounds();
                    GameObject item = NewObject("fracture bone " + bone, root.transform);
                    item.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var renderer = item.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = wound;
                    ApplyVariation(renderer, 0, seed, false, true);
                }
                var anchor = new ProceduralLimbWoundGeometry.EmissionAnchor(new Vector3(0f, 0f, 0.012f), Vector3.forward, default);
                foreach (bool headOn in new[] { false, true })
                {
                    string view = headOn ? "front" : "3q";
                    string file = "fracture-leg-" + view + ".png";
                    Shoot(camera, sun, root.transform, root.transform, anchor, 0.06f, headOn, Path.Combine(output, file));
                    report.Shots.Add(new ShotReport { Case = caseReport.Name, Face = "fracture", View = view, File = file });
                }
                caseReport.Status = "Captured";
            }
            catch (Exception exception)
            {
                caseReport.Status = "Failed";
                caseReport.Reason = exception.Message;
                Debug.LogException(exception);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        /// <summary>
        /// FractureVisual's concealing collar on a flat skin plane: a centre and three 20-sided rings at 0.45, 0.78
        /// and 1 of the opening, with its wound colour and, when the build has the channel, its rim distance.
        /// </summary>
        private static Mesh FractureCollar(bool withAnatomy)
        {
            const int sides = 20;
            const float halfWidth = 0.047f, halfHeight = 0.024f;
            var vertices = new List<Vector3> { new Vector3(0f, 0f, 0.003f) };
            var uv = new List<Vector2> { new Vector2(0.5f, 0.5f) };
            var anatomy = new List<Vector2> { new Vector2(1f, 1f) };
            for (int ring = 0; ring < 3; ring++)
            {
                float radius = ring == 0 ? 0.45f : ring == 1 ? 0.78f : 1f;
                float lift = ring == 1 ? 0.004f : ring == 2 ? 0.0008f : 0.003f;
                for (int i = 0; i < sides; i++)
                {
                    float angle = i * Mathf.PI * 2f / sides;
                    float irregular = 1f + Mathf.Sin(angle * 5f + 77f) * 0.06f;
                    float x = Mathf.Cos(angle) * radius * irregular, y = Mathf.Sin(angle) * radius * irregular;
                    vertices.Add(new Vector3(x * halfWidth, y * halfHeight, lift));
                    uv.Add(new Vector2(x, y) * 0.5f + Vector2.one * 0.5f);
                    anatomy.Add(new Vector2(1f - radius, 1f));
                }
            }
            var triangles = new List<int>();
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                // FractureVisual's order; with counter-clockwise rings it already faces +z (the outward direction).
                triangles.AddRange(new[] { 0, 1 + i, 1 + next });
                for (int ring = 0; ring < 2; ring++)
                {
                    int a = 1 + ring * sides + i, b = 1 + ring * sides + next;
                    triangles.AddRange(new[] { a, a + sides, b + sides, a, b + sides, b });
                }
            }
            var mesh = new Mesh { name = "fracture collar" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(vertices.Select(_ => Vector3.forward).ToList());
            mesh.SetUVs(0, uv);
            if (withAnatomy) mesh.SetUVs(3, anatomy);
            mesh.SetColors(vertices.Select(_ => new Color(0.92f, 0f, 0.7f, 0.85f)).ToList());
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        #endregion

        #region Rendering

        private static Camera BuildDaylightRig(out Light sun)
        {
            var skybox = new Material(Shader.Find("Skybox/Procedural"));
            skybox.SetFloat("_SunSize", 0.03f);
            skybox.SetFloat("_AtmosphereThickness", 0.9f);
            skybox.SetColor("_GroundColor", new Color(0.36f, 0.33f, 0.29f));
            skybox.SetFloat("_Exposure", 1.15f);
            RenderSettings.skybox = skybox;
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.56f, 0.62f, 0.72f);
            RenderSettings.ambientEquatorColor = new Color(0.44f, 0.44f, 0.42f);
            RenderSettings.ambientGroundColor = new Color(0.24f, 0.22f, 0.19f);
            // Edit-mode batch runs never bake lighting: set the probe the shaders read directly.
            var ambient = new SphericalHarmonicsL2();
            ambient.AddAmbientLight(RenderSettings.ambientEquatorColor);
            ambient.AddDirectionalLight(Vector3.up, (RenderSettings.ambientSkyColor - RenderSettings.ambientEquatorColor) * 1.4f, 1f);
            ambient.AddDirectionalLight(Vector3.down, (RenderSettings.ambientGroundColor - RenderSettings.ambientEquatorColor) * 1.4f, 1f);
            RenderSettings.ambientProbe = ambient;

            sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.95f, 0.86f);
            sun.intensity = 1.25f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.shadowBias = 0.02f;
            sun.shadowNormalBias = 0.1f;
            QualitySettings.shadowDistance = 5f;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowCascades = 1;

            var camera = new GameObject("Capture camera").AddComponent<Camera>();
            camera.fieldOfView = FieldOfView;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 50f;
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowMSAA = true;

            // Wet tissue needs something to reflect: a cubemap of the same sky.
            var reflection = new Cubemap(128, TextureFormat.RGBA32, true);
            camera.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            camera.RenderToCubemap(reflection);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = reflection;
            RenderSettings.reflectionIntensity = 1f;
            return camera;
        }

        /// <summary>
        /// Turns the case so the stump faces <see cref="FaceDirection"/> at the origin, then renders it either head-on
        /// or from a three-quarter angle. Light stays fixed relative to the camera, so every case is lit alike.
        /// </summary>
        private static void Shoot(Camera camera, Light sun, Transform root, Transform space,
            ProceduralLimbWoundGeometry.EmissionAnchor anchor, float frame, bool headOn, string path)
        {
            root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Vector3 position = space.TransformPoint(anchor.Position);
            Vector3 normal = space.TransformDirection(anchor.Normal).normalized;
            Quaternion turn = Quaternion.FromToRotation(normal, FaceDirection);
            root.SetPositionAndRotation(-(turn * position), turn);

            Vector3 view = headOn ? FaceDirection : (Quaternion.AngleAxis(-42f, Vector3.up) * FaceDirection + Vector3.up * 0.25f).normalized;
            float distance = frame / Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad);
            camera.transform.position = view * distance;
            camera.transform.LookAt(Vector3.zero, Vector3.up);
            // Sun from the camera's upper left, slightly behind it.
            Vector3 incoming = (-camera.transform.forward * 0.75f + camera.transform.up * 0.85f - camera.transform.right * 0.55f).normalized;
            sun.transform.rotation = Quaternion.LookRotation(-incoming, Vector3.up);

            var target = new RenderTexture(ImageSize, ImageSize, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
            target.Create();
            camera.targetTexture = target;
            camera.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var image = new Texture2D(ImageSize, ImageSize, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, ImageSize, ImageSize), 0, 0);
            image.Apply();
            RenderTexture.active = previous;
            camera.targetTexture = null;
            File.WriteAllBytes(path, image.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(image);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }

        /// <summary>
        /// Binds EFT's flesh and blood textures from the installed effects bundle (as the runtime does via
        /// EftWoundTextures). Missing textures are replaced with flat stand-ins and reported.
        /// </summary>
        private static string BindEftTextures(Material material, string gameRoot)
        {
            string path = Path.Combine(gameRoot, "EscapeFromTarkov_Data/StreamingAssets/Windows/assets/systems/effects/particlesystems/effects.bundle");
            AssetBundle bundle = File.Exists(path) ? AssetBundle.LoadFromFile(path) : null;
            // The decal textures are not top-level bundle assets; they load as dependencies of its materials.
            bundle?.LoadAllAssets();
            Texture2D[] loaded = Resources.FindObjectsOfTypeAll<Texture2D>();
            string[] names = { "decal_flesh2", "decal_flesh2_nrm", "blood_splash_d", "blood_splash_n" };
            string[] properties = { "_FleshTex", "_FleshNormal", "_BloodTex", "_BloodNormal" };
            var missing = new List<string>();
            for (int index = 0; index < names.Length; index++)
            {
                Texture2D texture = loaded.FirstOrDefault(t => t.name == names[index]);
                if (texture == null)
                {
                    missing.Add(names[index]);
                    texture = Flat(index switch { 0 => new Color(0.45f, 0.11f, 0.09f), 2 => new Color(0.20f, 0.01f, 0.01f), _ => new Color(0.5f, 0.5f, 1f) });
                }
                material.SetTexture(properties[index], texture);
            }
            return missing.Count == 0 ? "EFT effects.bundle: " + string.Join(", ", names)
                : "substituted flat textures for " + string.Join(", ", missing);
        }

        private static Texture2D Flat(Color color)
        {
            var texture = new Texture2D(2, 2);
            texture.SetPixels(Enumerable.Repeat(color, 4).ToArray());
            texture.Apply();
            return texture;
        }

        private static GameObject NewObject(string name, Transform parent)
        {
            var item = new GameObject(name);
            item.transform.SetParent(parent, false);
            return item;
        }

        #endregion
    }
}
#endif
