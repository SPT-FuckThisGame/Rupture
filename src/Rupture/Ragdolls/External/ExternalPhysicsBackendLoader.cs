using System;
using System.IO;
using System.Reflection;
using BepInEx;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace Rupture.Ragdolls.External;

internal static class ExternalPhysicsBackendLoader
{
	private const string ManagedAssemblyName = "Rupture.PhysXBackend.dll";
	private const string RuntimeTypeName = "Rupture.PhysXBackend.ExternalPhysXRuntime";
	private static IExternalPhysicsRuntime _runtime;
	private static string _failure;
	private static bool _attempted;
	/// <summary>Held so removal passes the delegate that was added: every conversion creates a new one.</summary>
	private static UnityAction<Scene, LoadSceneMode> _sceneLoadedHandler;

	internal static IExternalPhysicsRuntime Runtime => _runtime;
	internal static string Failure => _failure;

	internal static bool TryLoad(ExternalBackendOptions options, out IExternalPhysicsRuntime runtime, out string failure)
	{
		if (_runtime != null)
		{
			runtime = _runtime;
			failure = null;
			return true;
		}
		if (_attempted)
		{
			runtime = null;
			failure = _failure;
			return false;
		}
		_attempted = true;

		try
		{
			string backendRoot = WoundResources.PluginRoot;
			Assembly assembly = LoadAssembly();
			options.BackendRoot = backendRoot;
			options.CacheRoot = ResolveCacheRoot(backendRoot);
			Type runtimeType = assembly.GetType(RuntimeTypeName, throwOnError: true, ignoreCase: false);
			if (!typeof(IExternalPhysicsRuntime).IsAssignableFrom(runtimeType))
			{
				throw new InvalidCastException($"{RuntimeTypeName} does not implement the RPT external backend contract.");
			}
			_runtime = (IExternalPhysicsRuntime)Activator.CreateInstance(runtimeType);
			_runtime.Initialize(options);
			_sceneLoadedHandler = (Action<Scene, LoadSceneMode>)OnSceneLoaded;
			SceneManager.add_sceneLoaded(_sceneLoadedHandler);
			runtime = _runtime;
			failure = null;
			return true;
		}
		catch (Exception exception)
		{
			_failure = $"{exception.GetType().Name}: {exception.Message}";
			try { _runtime?.Dispose(); } catch { }
			_runtime = null;
			runtime = null;
			failure = _failure;
			return false;
		}
	}

	/// <summary>The backend's assembly; loading it again returns the same one. Starts nothing.</summary>
	internal static Assembly LoadAssembly()
	{
		string path = Path.Combine(WoundResources.PluginRoot, ManagedAssemblyName);
		if (!File.Exists(path)) throw new FileNotFoundException("The opt-in external backend is not installed.", path);
		return Assembly.LoadFrom(path);
	}

	/// <summary>
	/// The cooked-mesh cache lives in <c>BepInEx/cache/Rupture</c>. Builds before 1.7.0 kept it in the plugin folder's
	/// <c>cache</c>; that folder is moved over once (files the new cache already has are dropped). A failed move only costs
	/// recooking, so it is logged and the new location is used regardless.
	/// </summary>
	private static string ResolveCacheRoot(string backendRoot)
	{
		string cacheParent = BepInEx.Paths.CachePath;
		string cacheRoot = Path.Combine(cacheParent, "Rupture");
		string legacyRoot = Path.Combine(backendRoot, "cache");
		if (!Directory.Exists(legacyRoot)) return cacheRoot;
		try
		{
			if (!Directory.Exists(cacheRoot))
			{
				Directory.CreateDirectory(cacheParent);
				Directory.Move(legacyRoot, cacheRoot);
			}
			else
			{
				foreach (string file in Directory.GetFiles(legacyRoot))
				{
					string target = Path.Combine(cacheRoot, Path.GetFileName(file));
					if (File.Exists(target)) File.Delete(file);
					else File.Move(file, target);
				}
				Directory.Delete(legacyRoot, recursive: true);
			}
			RupturePlugin.Log.LogInfo($"Moved the PhysX mesh cache from {legacyRoot} to {cacheRoot}.");
		}
		catch (Exception exception)
		{
			RupturePlugin.Log.LogWarning($"Could not move the PhysX mesh cache from {legacyRoot} to {cacheRoot}; meshes missing there are cooked again. {exception.GetType().Name}: {exception.Message}");
		}
		return cacheRoot;
	}

	internal static void ResetRaid()
	{
		try { _runtime?.ResetRaid(); }
		catch (Exception exception)
		{
			RupturePlugin.Log.LogWarning($"External PhysX raid reset failed: {exception.Message}");
		}
		finally
		{
			// Runtime options are raid-scoped. Unload the optional backend here so
			// environment, mesh-extraction and dispatcher changes are observed on
			// the next raid without requiring a game restart.
			Shutdown();
		}
	}

	internal static void Shutdown()
	{
		if (_sceneLoadedHandler != null) SceneManager.remove_sceneLoaded(_sceneLoadedHandler);
		_sceneLoadedHandler = null;
		try { _runtime?.Dispose(); } catch { }
		_runtime = null;
		_failure = null;
		_attempted = false;
	}

	private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
	{
		try { _runtime?.NotifySceneLoaded(scene); }
		catch (Exception exception)
		{
			RupturePlugin.Log.LogWarning($"External PhysX late-scene notification failed for {scene.name}: {exception.Message}");
		}
	}
}
