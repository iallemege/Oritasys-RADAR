using System;
using System.Reflection;

namespace RDA
{
    // Exact native contracts only. A shared transform root is not proof of ownership.
    internal sealed class LocalRadarFeed : IDisposable
    {
        private readonly Type _radarType;
        private readonly FieldInfo _attachedUnit;
        private readonly EventInfo _warningEvent;
        private readonly Action<object> _onDetection;
        private readonly Action<object> _onWarning;
        private readonly Action<string> _warn;
        private object? _owner;
        private WarningSubscription? _subscription;

        internal LocalRadarFeed(Type detectorType, Type radarType, Type aircraftType,
            Action<object> onDetection, Action<object> onWarning, Action<string> warn)
        {
            _radarType = radarType;
            _attachedUnit = detectorType.GetField("attachedUnit", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingFieldException(detectorType.FullName, "attachedUnit");
            _warningEvent = aircraftType.GetEvent("onRadarWarning", BindingFlags.Instance | BindingFlags.Public)
                ?? throw new MissingMemberException(aircraftType.FullName, "onRadarWarning");
            _onDetection = onDetection;
            _onWarning = onWarning;
            _warn = warn;
        }

        internal bool OwnsRadar(object? detector) => _owner != null && detector != null &&
            _radarType.IsInstanceOfType(detector) && ReferenceEquals(_attachedUnit.GetValue(detector), _owner);

        internal void Detect(object detector, object? target, bool originalRan)
        {
            long started = PerformanceStats.Begin();
            PerformanceStats.Count(PerfCount.DetectionCallbacks);
            try
            {
                if (!originalRan || target == null || ReferenceEquals(target, _owner) || !OwnsRadar(detector))
                {
                    PerformanceStats.Count(PerfCount.RejectedDetections);
                    return;
                }
                PerformanceStats.Count(PerfCount.LocalDetections);
                _onDetection(target);
            }
            finally { PerformanceStats.End(PerfPhase.DetectionCallback, started); }
        }

        internal void SetOwner(object? owner)
        {
            if (ReferenceEquals(owner, _owner)) return;
            // Invalidate old callbacks before removing the handler (including captured invocation lists).
            _owner = null;
            _subscription?.Dispose();
            _subscription = null;
            _owner = owner;
            if (owner == null) return;
            try
            {
                _subscription = new WarningSubscription(this, owner, _warningEvent);
            }
            catch (Exception ex)
            {
                _warn("Local radar warning subscription unavailable: " + ex.Message);
            }
        }

        public void Dispose() => SetOwner(null);

        private sealed class WarningSubscription : IDisposable
        {
            private readonly LocalRadarFeed _feed;
            private readonly object _owner;
            private readonly EventInfo _event;
            private readonly Delegate _handler;

            internal WarningSubscription(LocalRadarFeed feed, object owner, EventInfo warningEvent)
            {
                _feed = feed;
                _owner = owner;
                _event = warningEvent;
                Type handlerType = warningEvent.EventHandlerType ?? throw new InvalidOperationException("Missing warning delegate");
                MethodInfo invoke = handlerType.GetMethod("Invoke")!;
                ParameterInfo[] args = invoke.GetParameters();
                if (invoke.ReturnType != typeof(void) || args.Length != 1 || args[0].ParameterType.IsByRef)
                    throw new InvalidOperationException("Unexpected onRadarWarning signature");
                MethodInfo receive = typeof(WarningSubscription).GetMethod(nameof(Receive), BindingFlags.Instance | BindingFlags.NonPublic)!
                    .MakeGenericMethod(args[0].ParameterType);
                _handler = Delegate.CreateDelegate(handlerType, this, receive);
                _event.AddEventHandler(owner, _handler);
            }

            private void Receive<T>(T payload)
            {
                if (!ReferenceEquals(_feed._owner, _owner) || payload == null) return;
                long started = PerformanceStats.Begin();
                PerformanceStats.Count(PerfCount.WarningEvents);
                try { _feed._onWarning(payload); }
                catch (Exception ex) { Log.Debug("Local RWR event: " + ex.Message); }
                finally { PerformanceStats.End(PerfPhase.RadarWarning, started); }
            }

            public void Dispose()
            {
                try { _event.RemoveEventHandler(_owner, _handler); }
                catch (Exception ex) { _feed._warn("Local RWR unsubscribe failed: " + ex.Message); }
            }
        }
    }
}
