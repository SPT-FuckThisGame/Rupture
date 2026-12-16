using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

internal static class ReliabilityBehaviorTests
{
	private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
	private static void Check(bool condition, string message)
	{
		if (!condition) throw new Exception(message);
		Console.WriteLine("PASS: " + message);
	}

	internal static void Run(Assembly rupture)
	{
		TestCommit(rupture);
		TestEvents(rupture);
		TestEffectLifetimes(rupture);
		TestFixedSimulationClock(rupture);
		string sourceRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(rupture.Location), "../../../.."));
		string configuration = new DirectoryInfo(Path.GetDirectoryName(rupture.Location)).Parent.Name;
		Assembly backend = Assembly.LoadFrom(Path.Combine(sourceRoot, "Rupture.PhysXBackend/bin", configuration, "netstandard2.1/Rupture.PhysXBackend.dll"));
		TestOwnership(backend);
		BackendThreadingTests.Run(backend);
		TestOwnerWatchdog(backend);
		TestHash(backend);
	}

	private static void TestFixedSimulationClock(Assembly assembly)
	{
		Type type = assembly.GetType("Rupture.Ragdolls.Classes.SimulationStepPolicy", true);
		float step = (float)type.GetField("StepSeconds", Flags).GetValue(null);
		int cap = (int)type.GetField("MaximumStepsPerFrame", Flags).GetValue(null);
		MethodInfo advance = type.GetMethod("Advance", Flags), completed = type.GetMethod("BatchCompleted", Flags),
			discard = type.GetMethod("Discard", Flags), alpha = type.GetMethod("PresentationAlpha", Flags);
		PropertyInfo dropped = type.GetProperty("DroppedSeconds", Flags);
		object Create() => Activator.CreateInstance(type, true);
		int Advance(object clock, float delta) => (int)advance.Invoke(clock, new object[] { delta });
		float Alpha(object clock, bool headless = false) => (float)alpha.Invoke(clock, new object[] { headless });
		Check(Math.Abs(step - 1f / 60f) < 1e-7f && cap == 4, "every role steps at a fixed 60 Hz with at most four steps per frame");

		foreach (int fps in new[] { 20, 30, 60, 75, 144, 240 })
		{
			object clock = Create();
			int steps = 0;
			for (int frame = 0; frame < fps * 10; frame++) steps += Advance(clock, 1f / fps);
			Check(Math.Abs(steps - 600) <= 1, "ten seconds at " + fps + " FPS owe 600 fixed steps (got " + steps + ")");
		}

		object stalled = Create();
		Check(Advance(stalled, 0.5f) == cap && Math.Abs((double)dropped.GetValue(stalled) - (0.5d - cap * step)) < 0.0005d &&
			Advance(stalled, 0.001f) == 0, "a stalled frame owes four steps and drops the rest instead of catching up");
		foreach (float invalid in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
			Check(Advance(Create(), invalid) == 0, "invalid frame time owes no steps: " + invalid);

		object empty = Create();
		Advance(empty, 0.05f);
		Check(Alpha(empty) == 1f, "without batch history bodies present the latest pose");
		object served = Create();
		Advance(served, 0.03f);
		completed.Invoke(served, new object[] { step });
		Advance(served, 0.005f);
		Check(Alpha(served) < 1f && Alpha(served, headless: true) == 1f, "the headless always presents the latest batch");

		// Frame loop as in ShadowRagdollWorld.LateUpdate: a batch submitted in one frame completes in the next. The drawn
		// simulation time (previous batch end + alpha × batch span) must advance by exactly the previous frame's real time.
		double ContinuityError(float[] deltas)
		{
			object clock = Create();
			int pending = 0;
			double end = 0, start = 0, lastDrawn = 0, largest = 0;
			for (int frame = 0; frame < 900; frame++)
			{
				int owed = Advance(clock, deltas[frame % deltas.Length]);
				if (pending > 0)
				{
					completed.Invoke(clock, new object[] { pending * step });
					start = end;
					end += pending * step;
				}
				pending = owed;
				double drawn = start + Alpha(clock) * (end - start);
				if (frame > 10) largest = Math.Max(largest, Math.Abs(drawn - lastDrawn - deltas[(frame - 1) % deltas.Length]));
				lastDrawn = drawn;
			}
			return largest;
		}
		foreach (float frameDelta in new[] { 1f / 240f, 1f / 144f, 1f / 75f, 1f / 60f, 1f / 45f, 1f / 30f, 1f / 20f })
			Check(ContinuityError(new[] { frameDelta }) < 0.0005d, "drawn simulation time moves continuously with real time at " + Math.Round(1f / frameDelta) + " FPS");
		Check(ContinuityError(new[] { 1f / 144f, 1f / 90f, 1f / 144f, 1f / 50f, 1f / 144f, 1f / 120f }) < 0.0005d,
			"drawn simulation time moves continuously with real time under uneven frame times");

		object idle = Create();
		Advance(idle, 0.02f);
		completed.Invoke(idle, new object[] { step });
		int idleOwed = Advance(idle, 0.02f);
		discard.Invoke(idle, new object[] { idleOwed });
		Check(Alpha(idle) == 1f, "discarded idle steps leave no batch history to blend");
	}

	private static void TestEvents(Assembly assembly)
	{
		MethodInfo apply = assembly.GetType("Rupture.EventAdmission", true).GetMethod("TryApply", Flags);
		var received = new HashSet<uint>();
		int attempts = 0;
		bool Ready() { attempts++; return attempts >= 3; }
		bool Try() => (bool)apply.Invoke(null, new object[] { received, 123u, (Func<bool>)Ready });
		Check(!Try() && !Try() && received.Count == 0, "missing observer geometry leaves the event available for retry");
		Check(Try() && Try() && received.SetEquals(new[] { 123u }) && attempts == 3,
			"admitted observer sever commits deduplication exactly once");
		bool threw = false;
		try { apply.Invoke(null, new object[] { received, 124u, (Func<bool>)(() => throw new Exception("admission failure")) }); }
		catch (TargetInvocationException) { threw = true; }
		Check(threw && !received.Contains(124u), "throwing admission cannot consume an unapplied event");
	}

	private sealed class Effect { internal bool Alive = true; internal bool Bleeding = true; }
	private static void TestEffectLifetimes(Assembly assembly)
	{
		Type type = assembly.GetType("Rupture.EffectLifetimes`1", true).MakeGenericType(typeof(Effect));
		object registry = Activator.CreateInstance(type, true);
		var effects = new List<Effect>();
		for (uint index = 1; index <= 256; index++)
		{
			var effect = new Effect(); effects.Add(effect);
			type.GetMethod("Start", Flags).Invoke(registry, new object[] { index, effect });
		}
		int stops = 0;
		Action<Effect> stop = _ => stops++;
		Func<Effect, bool> ended = effect => !effect.Alive || !effect.Bleeding;
		void Poll() => type.GetMethod("StopWhere", Flags).Invoke(registry, new object[] { ended, stop });
		// No visual emitter is created. All 256 logical effects must still terminate.
		for (int index = 0; index < effects.Count; index++)
			if (index % 2 == 0) effects[index].Alive = false; else effects[index].Bleeding = false;
		Poll(); Poll();
		Check(stops == 256, "headless or visually evicted effects stop once on death/despawn or healing");
		type.GetMethod("Start", Flags).Invoke(registry, new object[] { 1u, new Effect { Alive = false } });
		type.GetMethod("Remove", Flags).Invoke(registry, new object[] { 1u });
		Poll();
		Check(stops == 256, "remote stop echo removes authority lifecycle without publishing another stop");
		type.GetMethod("Start", Flags).Invoke(registry, new object[] { 2u, new Effect { Alive = false } });
		type.GetMethod("Clear", Flags).Invoke(registry, null);
		Poll();
		Check(stops == 256, "raid reset drops logical effects without leaking stops into the next raid");
	}

	private static void TestCommit(Assembly assembly)
	{
		Type type = assembly.GetType("Rupture.CommitTransaction", true);
		for (int failing = 0; failing < 6; failing++)
		{
			object transaction = Activator.CreateInstance(type, true);
			int[] meshes = new int[6];
			for (int index = 0; index < meshes.Length; index++)
			{
				int slot = index;
				Action apply = () => { meshes[slot] = 1; if (slot == failing) throw new InvalidOperationException("injected after swap"); };
				Action undo = () => meshes[slot] = 0;
				type.GetMethod("Add", Flags).Invoke(transaction, new object[] { apply, undo });
			}
			bool rejected = false;
			try { type.GetMethod("Commit", Flags).Invoke(transaction, null); }
			catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { rejected = true; }
			Check(rejected && meshes.All(value => value == 0), "partial renderer/LOD transaction rolls back at stage " + failing);
		}
		object success = Activator.CreateInstance(type, true);
		bool committed = false, undone = false;
		type.GetMethod("Add", Flags).Invoke(success, new object[] { (Action)(() => committed = true), (Action)(() => undone = true) });
		type.GetMethod("Commit", Flags).Invoke(success, null);
		try { throw new Exception("cosmetic failure after commit"); } catch { }
		Check(committed && !undone, "completed transaction retains transferred ownership after cosmetic failure");
	}

	private static void TestOwnership(Assembly assembly)
	{
		Type type = assembly.GetType("Rupture.PhysXBackend.OwnedResult`1", true).MakeGenericType(typeof(object));
		MethodInfo publish = type.GetMethod("TryPublish", Flags), take = type.GetMethod("Take", Flags);
		for (int order = 0; order < 3; order++)
		{
			object result = Activator.CreateInstance(type, true), actor = new object();
			int releases = 0;
			using var created = new ManualResetEventSlim();
			using var resume = new ManualResetEventSlim();
			var worker = new Thread(() =>
			{
				if (order == 0) { created.Set(); resume.Wait(); }
				if (!(bool)publish.Invoke(result, new[] { actor })) Interlocked.Increment(ref releases);
				if (order != 0) { created.Set(); resume.Wait(); }
			});
			worker.Start();
			Check(created.Wait(5000), "native publication barrier reached " + order);
			object owned = take.Invoke(result, null);
			if (owned != null) releases++;
			resume.Set();
			Check(worker.Join(5000), "native publication worker finished " + order);
			Check(releases == 1 && take.Invoke(result, null) == null,
				"cancellation before publication, before completion, or handoff releases exactly once: " + order);
		}
	}

	private static void TestOwnerWatchdog(Assembly assembly)
	{
		Type type = assembly.GetType("Rupture.PhysXBackend.ExternalPhysXRuntime", true);
		foreach (bool queuedBehindOtherWork in new[] { false, true })
		{
		object runtime = Activator.CreateInstance(type);
		using var release = new ManualResetEventSlim();
		using var entered = new ManualResetEventSlim();
		var owner = new Thread(() => type.GetMethod("OwnerLoop", Flags).Invoke(runtime, null)) { IsBackground = true };
		type.GetField("_ownerThread", Flags).SetValue(runtime, owner);
		owner.Start();
		if (queuedBehindOtherWork)
		{
			type.GetMethod("EnqueueOwner", Flags).Invoke(runtime, new object[] {
				(Action)(() => { entered.Set(); release.Wait(); }), "blocked-preceding-work" });
			Check(entered.Wait(5000), "preceding owner operation entered before waiting caller");
		}
		Stopwatch elapsed = Stopwatch.StartNew();
		bool timedOut = false;
		string timeoutMessage = null;
		try
		{
			type.GetMethod("InvokeOwner", Flags).Invoke(runtime, new object[] { (Action)(() => { entered.Set(); release.Wait(); }), "waiting-operation" });
		}
		catch (TargetInvocationException error) when (error.InnerException is TimeoutException) { timedOut = true; timeoutMessage = error.InnerException.Message; }
		finally { release.Set(); }
		Check(entered.IsSet && timedOut && elapsed.ElapsedMilliseconds < 3000 &&
			(bool)type.GetField("_ownerThreadUnresponsive", Flags).GetValue(runtime),
			"non-step owner operation times out and quarantines the backend");
		Check(timeoutMessage.Contains("waiting=waiting-operation") &&
			timeoutMessage.Contains(queuedBehindOtherWork ? "executing=blocked-preceding-work" : "executing=waiting-operation") &&
			timeoutMessage.Contains("waitingStarted=" + (!queuedBehindOtherWork)),
			"watchdog distinguishes queued wait from the executing operation: " + queuedBehindOtherWork);
		Check(owner.Join(5000), "quarantined owner exits safely when stalled work returns");
		bool rejected = false;
		try { type.GetMethod("InvokeOwner", Flags).Invoke(runtime, new object[] { (Action)(() => throw new Exception("must never execute")), "rejected-operation" }); }
		catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { rejected = true; }
		Check(rejected, "quarantine rejects later work instead of waiting on a stopped owner");
		((IDisposable)runtime).Dispose();
		}
	}

	private static void TestHash(Assembly assembly)
	{
		MethodInfo hash = assembly.GetType("Rupture.PhysXBackend.MeshGeometry", true).GetMethod("HashGeometry", Flags);
		Vector3[] fixture = { new Vector3(-0f, 1.25f, -9.5f), new Vector3(float.Epsilon, float.MaxValue, float.NaN) };
		uint[] indices = { 0, 1, uint.MaxValue };
		List<byte> bytes = new List<byte>();
		foreach (Vector3 vertex in fixture) { bytes.AddRange(BitConverter.GetBytes(vertex.x)); bytes.AddRange(BitConverter.GetBytes(vertex.y)); bytes.AddRange(BitConverter.GetBytes(vertex.z)); }
		foreach (uint index in indices) bytes.AddRange(BitConverter.GetBytes(index));
		string expected = Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
		Check((string)hash.Invoke(null, new object[] { fixture, indices }) == expected, "allocation-free float writes preserve mesh hash bits and cache identity");
		// 2049 vertices and 3001 indices span several 12 KiB streaming chunks plus a partial tail; the digest must equal the one-shot byte stream.
		Vector3[] spanning = new Vector3[2049];
		for (int index = 0; index < spanning.Length; index++) spanning[index] = new Vector3(index * 0.5f, -index, index * 1e-3f);
		uint[] spanningIndices = new uint[3001];
		for (int index = 0; index < spanningIndices.Length; index++) spanningIndices[index] = (uint)(index * 7919);
		Check((string)hash.Invoke(null, new object[] { spanning, spanningIndices }) == ExpectedHash(spanning, spanningIndices),
			"chunk-streamed mesh hash equals the one-shot digest across chunk boundaries");
		Vector3[] large = new Vector3[100000];
		long before = GC.GetAllocatedBytesForCurrentThread();
		hash.Invoke(null, new object[] { large, Array.Empty<uint>() });
		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
		Check(allocated < 100000, "100k vertex hashing streams through a bounded chunk instead of one packed buffer, bytes=" + allocated);
	}

	private static string ExpectedHash(Vector3[] vertices, uint[] indices)
	{
		List<byte> bytes = new List<byte>();
		foreach (Vector3 vertex in vertices) { bytes.AddRange(BitConverter.GetBytes(vertex.x)); bytes.AddRange(BitConverter.GetBytes(vertex.y)); bytes.AddRange(BitConverter.GetBytes(vertex.z)); }
		foreach (uint index in indices) bytes.AddRange(BitConverter.GetBytes(index));
		return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
	}
}
