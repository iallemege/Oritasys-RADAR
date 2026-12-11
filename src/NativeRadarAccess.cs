using System;
using System.Reflection;

namespace RDA
{
    internal enum NativeRadarState { Unavailable, Unknown, Off, On, Damaged }

    // The game toggles aircraft.radar.activated, not Behaviour.enabled. Resolve the
    // actual local aircraft through the out-parameter API, never a loaded prefab.
    internal sealed class NativeRadarAccess
    {
        private readonly MethodInfo _localAircraft;
        private readonly FieldInfo _selectedRadar;
        private readonly FieldInfo _activated;
        private readonly MethodInfo _operational;
        private readonly Type _radarType;
        private readonly object?[] _outAircraft = new object?[1];

        internal NativeRadarAccess(Type managerType, Type aircraftType, Type radarType, Type detectorType)
        {
            _localAircraft = managerType.GetMethod("GetLocalAircraft", BindingFlags.Public | BindingFlags.Static,
                null, new[] { aircraftType.MakeByRefType() }, null)
                ?? throw new MissingMethodException("GameManager.GetLocalAircraft(out Aircraft)");
            if (_localAircraft.ReturnType != typeof(bool)) throw new InvalidOperationException("Unexpected local-aircraft API");
            _selectedRadar = aircraftType.GetField("radar", BindingFlags.Public | BindingFlags.Instance)
                ?? throw new MissingFieldException("Aircraft/Unit.radar");
            _activated = detectorType.GetField("activated", BindingFlags.Public | BindingFlags.Instance)
                ?? throw new MissingFieldException("TargetDetector.activated");
            _operational = detectorType.GetMethod("IsOperational", BindingFlags.Public | BindingFlags.Instance,
                null, Type.EmptyTypes, null) ?? throw new MissingMethodException("TargetDetector.IsOperational()");
            _radarType = radarType;
        }

        internal object? GetLocalAircraft()
        {
            _outAircraft[0] = null;
            try { return _localAircraft.Invoke(null, _outAircraft) is true ? _outAircraft[0] : null; }
            finally { _outAircraft[0] = null; }
        }

        internal object? GetSelectedRadar(object aircraft)
        {
            object? radar = _selectedRadar.GetValue(aircraft);
            return radar != null && _radarType.IsInstanceOfType(radar) ? radar : null;
        }

        internal NativeRadarState ReadState(object? radar)
        {
            if (radar == null || !_radarType.IsInstanceOfType(radar)) return NativeRadarState.Unavailable;
            if (_operational.Invoke(radar, Array.Empty<object>()) is false) return NativeRadarState.Damaged;
            object? activated = _activated.GetValue(radar);
            return activated is bool on ? (on ? NativeRadarState.On : NativeRadarState.Off) : NativeRadarState.Unknown;
        }

        internal static string Label(NativeRadarState state) => state switch
        {
            NativeRadarState.On => "RADAR ON",
            NativeRadarState.Off => "RADAR OFF",
            NativeRadarState.Damaged => "RADAR DAMAGED",
            NativeRadarState.Unavailable => "NO RADAR",
            _ => "RADAR STATE ?"
        };
    }
}
