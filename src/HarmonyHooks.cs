using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RDA
{
    internal static class HarmonyHooks
    {
        private static LocalRadarFeed? _localFeed;
        private static ContactProvider? _contacts;
        private static ModeState? _modes;
        private static readonly HashSet<string> Patched = new HashSet<string>();

        /// <summary>Local player aircraft from ContactProvider (null if not in mission).</summary>
        internal static object? LocalPlayerOrNull => _contacts?.Player;


        private static readonly string[] VanillaSkipMethods =
        {
            "ScanRadar", "TargetSearch"
        };

        internal static void Apply(Harmony harmony, RwrPanel rwr, ContactProvider contacts, ModeState modes)
        {
            _contacts = contacts;
            _modes = modes;

            try
            {
                GameReflect.EnsureDiscovered();
                PatchConfirmedDetections(harmony, rwr, contacts);

                // Prefix: skip vanilla scan/UI updates for local player only when DisableVanillaRadar.
                PatchVanillaSkipPrefix(harmony, GameReflect.TacScreen, "ScanRadar");
                PatchVanillaSkipPrefix(harmony, GameReflect.Radar, "ScanRadar", "TargetSearch");
                PatchVanillaSkipPrefix(harmony, GameReflect.TargetDetector, "TargetSearch");

                // STBY: local-player GetRadarReturn scaled by StandbyRcsFactor (default 0.8 = −20% RCS).
                PatchStandbyRcs(harmony);

                PatchMissileRelock(harmony);

                Log.Info("Harmony hooks applied (" + Patched.Count + " methods). Missing types fail soft.");
            }
            catch (Exception ex)
            {
                Log.Warn("Harmony apply failed softly: " + ex.Message);
            }
        }


        /// <summary>
        /// STBY RCS reduction for local player: Postfix on Aircraft/Unit GetRadarReturn (float).
        /// Multiplies __result by StandbyRcsFactor (default 0.8 = −20%). Fail-soft if methods missing.
        /// </summary>
        private static void PatchStandbyRcs(Harmony harmony)
        {
            try
            {
                HarmonyMethod postfix = new HarmonyMethod(typeof(HarmonyHooks), nameof(StandbyRcsPostfix));
                string[] names = { "GetRadarReturn", "get_RadarReturn" };
                foreach (Type? type in new Type?[] { GameReflect.Aircraft, GameReflect.Unit })
                {
                    if (type == null)
                    {
                        continue;
                    }

                    foreach (MethodInfo method in GameReflect.FindMethods(type, names))
                    {
                        if (method.ReturnType != typeof(float))
                        {
                            continue;
                        }

                        string key = "rcs:" + method.DeclaringType?.FullName + "::" + method.Name + "/" + method.GetParameters().Length;
                        if (!Patched.Add(key))
                        {
                            continue;
                        }

                        try
                        {
                            harmony.Patch(method, postfix: postfix);
                            Log.Info("Patched STBY RCS on " + key);
                        }
                        catch (Exception ex)
                        {
                            Patched.Remove(key);
                            Log.Debug("STBY RCS soft-fail " + key + ": " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("PatchStandbyRcs soft-fail: " + ex.Message);
            }
        }

        private static void StandbyRcsPostfix(object __instance, ref float __result)
        {
            try
            {
                if (_modes == null || _modes.Mode != RadarMode.Standby)
                {
                    return;
                }

                if (_contacts == null || !_contacts.InMission)
                {
                    return;
                }

                object? player = _contacts.Player;
                if (player == null || __instance == null)
                {
                    return;
                }

                if (!IsOwnedByLocalPlayer(__instance, player))
                {
                    return;
                }

                float factor = Config.StandbyRcsFactor.Value;
                if (factor > 0.01f && factor < 0.999f)
                {
                    __result *= factor;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("StandbyRcsPostfix soft-fail: " + ex.Message);
            }
        }

        private static void PatchVanillaSkipPrefix(Harmony harmony, Type? type, params string[] methodNames)
        {
            if (type == null || IsBiaType(type))
            {
                return;
            }

            HarmonyMethod prefix = new HarmonyMethod(typeof(HarmonyHooks), nameof(SkipVanillaForLocalPlayerPrefix));
            foreach (MethodInfo method in GameReflect.FindMethods(type, methodNames))
            {
                string key = "prefix:" + method.DeclaringType?.FullName + "::" + method.Name + "/" + method.GetParameters().Length;
                if (!Patched.Add(key))
                {
                    continue;
                }

                // Only prefix the named skip methods (avoid CanSeeRadarReturn etc. if FindMethods fuzzy-matched).
                bool wanted = false;
                foreach (string name in VanillaSkipMethods)
                {
                    if (string.Equals(method.Name, name, StringComparison.Ordinal))
                    {
                        wanted = true;
                        break;
                    }
                }

                if (!wanted)
                {
                    Patched.Remove(key);
                    continue;
                }

                try
                {
                    harmony.Patch(method, prefix: prefix);
                    Log.Info("Vanilla-skip prefix " + key);
                }
                catch (Exception ex)
                {
                    Log.Debug("Could not prefix " + key + ": " + ex.Message);
                    Patched.Remove(key);
                }
            }
        }

        /// <summary>
        /// Harmony Prefix: return false to skip original. Only for local player aircraft; AI unaffected.
        /// </summary>
        private static bool SkipVanillaForLocalPlayerPrefix(object __instance)
        {
            try
            {
                if (!Config.DisableVanillaRadar.Value)
                {
                    return true;
                }

                if (_contacts == null || !_contacts.InMission)
                {
                    return true;
                }

                object? player = _contacts.Player;
                if (player == null || __instance == null)
                {
                    return true;
                }

                if (IsOwnedByLocalPlayer(__instance, player))
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Vanilla-skip prefix soft-fail: " + ex.Message);
            }

            return true;
        }

        private static bool IsOwnedByLocalPlayer(object instance, object player)
        {
            if (ReferenceEquals(instance, player))
            {
                return true;
            }

            if (ReferenceEquals(instance, _contacts?.Radar) || ReferenceEquals(instance, _contacts?.TacScreen))
            {
                return true;
            }

            try
            {
                if (instance is Component comp)
                {
                    Component? playerComp = GameReflect.AsComponent(player);
                    if (playerComp != null)
                    {
                        Transform root = playerComp.transform.root;
                        if (comp.transform.root == root)
                        {
                            return true;
                        }

                        // Child of local aircraft
                        if (comp.transform.IsChildOf(playerComp.transform) ||
                            playerComp.transform.IsChildOf(comp.transform))
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // fail soft → do not skip
            }

            object? owner = GameReflect.FindMember(instance.GetType(),
                "aircraft", "Aircraft", "owner", "Owner", "unit", "Unit", "parent")?.Get(instance);
            if (owner != null && (ReferenceEquals(owner, player) ||
                                  (owner is Component oc && player is Component pc && oc.transform.root == pc.transform.root)))
            {
                return true;
            }

            return false;
        }

        private static void PatchConfirmedDetections(Harmony harmony, RwrPanel rwr, ContactProvider contacts)
        {
            try
            {
                Type detector = GameReflect.TargetDetector ?? throw new MissingMemberException("TargetDetector");
                Type radar = GameReflect.Radar ?? throw new MissingMemberException("Radar");
                Type aircraft = GameReflect.Aircraft ?? throw new MissingMemberException("Aircraft");
                Type unit = GameReflect.Unit ?? throw new MissingMemberException("Unit");
                MethodInfo method = detector.GetMethod("DetectTarget", BindingFlags.Instance | BindingFlags.Public,
                    null, new[] { unit }, null) ?? throw new MissingMethodException("TargetDetector.DetectTarget(Unit)");
                if (method.ReturnType != typeof(void) || method.DeclaringType != detector)
                    throw new InvalidOperationException("Unexpected DetectTarget contract");
                _localFeed = new LocalRadarFeed(detector, radar, aircraft,
                    contacts.IngestDetected, rwr.IngestRadarWarning, Log.Warn);
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(HarmonyHooks), nameof(ConfirmedDetectionPostfix)));
                Patched.Add("confirmed:" + method.DeclaringType?.FullName + "::" + method.Name);
                Log.Info("Confirmed local radar detections: TargetDetector.DetectTarget(Unit); RWR: local onRadarWarning event.");
            }
            catch (Exception ex)
            {
                _localFeed?.Dispose();
                _localFeed = null;
                Log.Warn("Confirmed radar feed unavailable (no broad query fallback): " + ex.Message);
            }
        }

        // __0 avoids argument-name dependencies and __args array allocation.
        private static void ConfirmedDetectionPostfix(object __instance, object __0, bool __runOriginal)
        {
            try { _localFeed?.Detect(__instance, __0, __runOriginal); }
            catch (Exception ex) { Log.Debug("Confirmed radar callback: " + ex.Message); }
        }

        internal static void SyncLocalAircraft(object? aircraft) => _localFeed?.SetOwner(aircraft);
        internal static bool IsLocalRadar(object? radar) => _localFeed?.OwnsRadar(radar) == true;

        internal static void ReleaseLocalFeed()
        {
            _localFeed?.Dispose();
            _localFeed = null;
            _contacts = null;
            _modes = null;
            Patched.Clear();
        }

        /// <summary>
        /// Prefix ARHSeeker.SlowUpdate (and ARMSeeker when it has null-target SD):
        /// try radar relock; optionally skip SlowUpdate while ownship radar still locks
        /// so null-target Detonate does not fire. Never prefixes Missile.Detonate.
        /// </summary>

        /// <summary>
        /// Prefix ARHSeeker.SlowChecks (and ARMSeeker when it has null-target SD):
        /// try radar relock; optionally skip SlowChecks while ownship radar still locks
        /// so null-target Detonate does not fire. Never prefixes Missile.Detonate.
        /// </summary>
        private static void PatchMissileRelock(Harmony harmony)
        {
            try
            {
                MissileRadarSupport.EnsureTypes();
                HarmonyMethod prefix = new HarmonyMethod(
                    typeof(MissileRadarSupport),
                    nameof(MissileRadarSupport.SlowChecksRelockPrefix));

                TryPatchSeekerSlowChecks(harmony, MissileRadarSupport.ArhSeekerType, prefix, "ARHSeeker");

                Type? arm = MissileRadarSupport.ArmSeekerType;
                if (MissileRadarSupport.ArmSeekerLikelyHasNullTargetSuicide(arm))
                {
                    TryPatchSeekerSlowChecks(harmony, arm, prefix, "ARMSeeker");
                }
                else if (arm != null)
                {
                    Log.Debug("ARMSeeker present but no lockedTarget field — skip SlowChecks prefix");
                }
            }
            catch (Exception ex)
            {
                Log.Debug("PatchMissileRelock soft-fail: " + ex.Message);
            }
        }

        /// <summary>Never Harmony-patch BIA plugin types (BIARadar, BIAMfd, etc.).</summary>
        private static bool IsBiaType(Type? type)
        {
            if (type == null)
            {
                return false;
            }

            string name = type.Name ?? string.Empty;
            string full = type.FullName ?? string.Empty;
            string asm = type.Assembly?.GetName().Name ?? string.Empty;
            if (name.StartsWith("BIA", StringComparison.OrdinalIgnoreCase) ||
                full.IndexOf(".BIA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                asm.IndexOf("BIA", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return false;
        }

        private static void TryPatchSeekerSlowChecks(
            Harmony harmony, Type? seekerType, HarmonyMethod prefix, string label)
        {
            if (seekerType == null)
            {
                Log.Debug("Missile relock: " + label + " type not found (fail soft)");
                return;
            }

            if (IsBiaType(seekerType))
            {
                Log.Debug("Missile relock: skip BIA type " + seekerType.FullName);
                return;
            }

            foreach (MethodInfo method in GameReflect.FindMethods(seekerType,
                "SlowChecks", "slowChecks", "SlowUpdate", "slowUpdate"))
            {
                // Prefer SlowChecks; accept SlowUpdate as fallback name
                if (!string.Equals(method.Name, "SlowChecks", StringComparison.Ordinal) &&
                    !string.Equals(method.Name, "SlowUpdate", StringComparison.Ordinal))
                {
                    continue;
                }

                if (method.GetParameters().Length > 0)
                {
                    continue;
                }

                string key = "missileRelock:" + method.DeclaringType?.FullName + "::" + method.Name;
                if (!Patched.Add(key))
                {
                    continue;
                }

                try
                {
                    harmony.Patch(method, prefix: prefix);
                    Log.Info("Missile relock prefix on " + key);
                }
                catch (Exception ex)
                {
                    Patched.Remove(key);
                    Log.Debug("Could not prefix " + key + ": " + ex.Message);
                }
            }
        }

    }
}
