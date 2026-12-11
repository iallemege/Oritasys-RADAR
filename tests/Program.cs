using System;
using System.Collections.Generic;
using RDA;

internal static class Program
{
    private static int _checks;
    private static void Check(bool result, string name)
    {
        if (!result) throw new Exception(name);
        _checks++;
    }

    private static void Main()
    {
        var detections = new List<object>();
        var warnings = new List<object>();
        var failures = new List<string>();
        var a = new FakeAircraft();
        var b = new FakeAircraft();
        var target = new object();
        using var feed = new LocalRadarFeed(typeof(FakeDetector), typeof(FakeRadar), typeof(FakeAircraft),
            detections.Add, warnings.Add, failures.Add);
        var local = new FakeRadar(a);
        var foreign = new FakeRadar(b);
        feed.Detect(local, target, true);
        Check(detections.Count == 0, "No owner: reject detection");
        feed.SetOwner(a);
        feed.Detect(foreign, target, true);
        feed.Detect(new FakeDetector(a), target, true);
        feed.Detect(local, null, true);
        feed.Detect(local, a, true);
        feed.Detect(local, target, false);
        Check(detections.Count == 0, "Reject foreign, visual, null, ownship and skipped-original callbacks");
        feed.Detect(local, target, true);
        Check(detections.Count == 1 && ReferenceEquals(detections[0], target), "Accept confirmed local radar detection");
        Check(feed.OwnsRadar(new FakeRadar(a)), "Accept another radar attached to same local aircraft");
        Check(!feed.OwnsRadar(foreign), "Never infer ownership from scene hierarchy");

        feed.SetOwner(a);
        Check(a.Subscribers == 1, "Repeated sync does not duplicate event subscription");
        a.KnownRadarWarning();
        b.Emit(new Warning { emitter = target, detected = true });
        Check(warnings.Count == 0, "Queries and other aircraft warnings do not emit RWR events");
        a.Emit(new Warning { emitter = target, detected = true, isTarget = false });
        var received = (Warning)warnings[0];
        Check(ReferenceEquals(received.emitter, target) && received.detected && !received.isTarget,
            "Value-type warning payload preserves emitter and search flags");
        a.Emit(new Warning { emitter = target, detected = false, isTarget = true });
        Check(((Warning)warnings[1]).isTarget, "Preserve actual lock flag without manufacturing it");
        var stale = a.Capture();
        feed.SetOwner(b);
        Check(a.Subscribers == 0 && b.Subscribers == 1, "Aircraft switch detaches old and attaches new event");
        stale?.Invoke(new Warning { detected = true });
        a.Emit(new Warning { detected = true });
        Check(warnings.Count == 2, "Captured old invocation and old aircraft are ignored");
        feed.Detect(local, target, true);
        feed.Detect(foreign, target, true);
        Check(detections.Count == 2, "Ownership follows aircraft switch");
        feed.SetOwner(null);
        b.Emit(new Warning { detected = true });
        Check(b.Subscribers == 0 && warnings.Count == 2, "Leave mission detaches warnings");
        feed.SetOwner(a);
        feed.Dispose();
        Check(a.Subscribers == 0, "Plugin shutdown detaches warnings");
        Check(failures.Count == 0, "Native-shaped event contract attaches without reflection errors");

        var batch = new DetectionBatch(2);
        var first = new EqualObjects();
        var second = new EqualObjects();
        Check(batch.Add(first) == EnqueueResult.Added, "First callback queued");
        for (int i = 0; i < 10000; i++)
            if (batch.Add(first) != EnqueueResult.Duplicate) throw new Exception("Duplicate callback admitted");
        Check(batch.Count == 1, "Ten thousand repeats produce one queued identity");
        Check(batch.Add(second) == EnqueueResult.Added, "Use object identity, not overloaded equality");
        Check(batch.Add(new object()) == EnqueueResult.Full, "Pending memory is bounded");
        var drained = new List<object>();
        batch.DrainTo(drained);
        Check(drained.Count == 2 && batch.Count == 0, "Refresh drains each unique contact once");
        Check(batch.Add(first) == EnqueueResult.Added, "Same target can refresh next cycle");
        batch.Clear();
        batch.DrainTo(drained);
        Check(drained.Count == 0, "Standby/leave clears pending contacts");

        var lines = new List<string>();
        PerformanceStats.Tick(false, 0, 10, .01, "test", lines.Add);
        Check(PerformanceStats.Begin() == 0, "Diagnostics disabled: no timing");
        PerformanceStats.Tick(true, 0, 10, .01, "test", lines.Add);
        PerformanceStats.Count(PerfCount.LocalDetections);
        long start = PerformanceStats.Begin();
        PerformanceStats.End(PerfPhase.Ingestion, start);
        for (int i = 1; i < 10; i++) PerformanceStats.Tick(true, i, 10, .01, "test", lines.Add);
        Check(lines.Count == 0, "No per-frame diagnostic output");
        PerformanceStats.Tick(true, 10, 10, .01, "test", lines.Add);
        Check(lines.Count == 1 && lines[0].Contains("LocalDetections=1") && lines[0].Contains("Ingestion[n=1"),
            "One aggregate reports callback counts and phase samples");
        PerformanceStats.Tick(true, 20, 10, .01, "test", lines.Add);
        Check(lines[1].Contains("LocalDetections=0") && lines[1].Contains("Ingestion[n=0"), "Counters reset between windows");
        PerformanceStats.Tick(false, 21, 10, .01, "test", lines.Add);
        PerformanceStats.Tick(false, 99, 10, .01, "test", lines.Add);
        Check(lines.Count == 2 && PerformanceStats.Begin() == 0, "Disabling diagnostics stops logging and timing");
        var native = new NativeRadarAccess(typeof(FakeManager), typeof(FakeAircraft), typeof(FakeRadar), typeof(FakeDetector));
        FakeManager.Current = a;
        Check(ReferenceEquals(native.GetLocalAircraft(), a), "Resolve native out-parameter aircraft, not prefabs");
        a.radar = local;
        Check(ReferenceEquals(native.GetSelectedRadar(a), local), "Use aircraft selected radar");
        local.activated = true;
        local.enabled = false;
        Check(native.ReadState(local) == NativeRadarState.On, "Radar activated despite disabled Unity behaviour");
        local.activated = false;
        local.enabled = true;
        Check(native.ReadState(local) == NativeRadarState.Off, "Radar disarmed despite enabled Unity behaviour");
        a.radar = foreign;
        Check(ReferenceEquals(native.GetSelectedRadar(a), foreign), "Follow native radar replacement");
        local.damaged = true;
        Check(native.ReadState(local) == NativeRadarState.Damaged, "Damaged radar is distinct from switch off");
        a.radar = new FakeDetector(a);
        Check(native.GetSelectedRadar(a) == null && native.ReadState(null) == NativeRadarState.Unavailable,
            "Optical detector is not reported as radar");
        FakeManager.Current = null;
        Check(native.GetLocalAircraft() == null, "Leaving aircraft does not retain an out-parameter reference");
        Console.WriteLine($"PASS: {_checks} regression checks (including 10,000 repeated callbacks).");
    }
}

internal class FakeDetector
{
    protected object attachedUnit;
    public bool activated;
    public bool enabled;
    public bool damaged;
    public bool IsOperational() => !damaged;
    public FakeDetector(object owner) { attachedUnit = owner; }
}
internal sealed class FakeRadar : FakeDetector { public FakeRadar(object owner) : base(owner) { } }
internal struct Warning { public object? emitter; public bool detected; public bool isTarget; }
internal sealed class FakeAircraft
{
    public FakeDetector? radar;
    public event Action<Warning>? onRadarWarning;
    public int Subscribers => onRadarWarning?.GetInvocationList().Length ?? 0;
    public bool KnownRadarWarning() => false;
    public void Emit(Warning warning) => onRadarWarning?.Invoke(warning);
    public Action<Warning>? Capture() => onRadarWarning;
}
internal sealed class EqualObjects
{
    public override bool Equals(object? obj) => true;
    public override int GetHashCode() => 1;
}
namespace RDA { internal static class Log { internal static void Debug(string message) { } } }

internal static class FakeManager
{
    internal static FakeAircraft? Current;
    public static bool GetLocalAircraft(out FakeAircraft? aircraft) { aircraft = Current; return aircraft != null; }
}
