using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Debug = UnityEngine.Debug;

namespace ParkedCarsStayPut
{
    internal static class Patcher
    {
        const string HarmonyId = "jonathanmonaghan.parkedcarsstayput";
        const string Tag = "[ParkedCarsStayPut] ";

        // Set to true, rebuild, and check output_log.txt to see every caller of
        // UpdateParkedVehicles (useful if cars still shuffle after a prop move).
        const bool LogAllCallers = false;

        static bool patched;
        static FieldInfo selectionField;                 // MoveIt.Action.selection (static)
        static readonly Dictionary<Type, Func<object, InstanceID>> idGetters =
            new Dictionary<Type, Func<object, InstanceID>>();

        static readonly MethodInfo Target = AccessTools.Method(
            typeof(VehicleManager), "UpdateParkedVehicles",
            new[] { typeof(float), typeof(float), typeof(float), typeof(float) });

        static readonly MethodInfo Replacement = AccessTools.Method(
            typeof(Patcher), nameof(UpdateParkedVehiclesIfNeeded));

        public static void Apply()
        {
            if (patched) return;
            if (Target == null) { Debug.LogWarning(Tag + "VehicleManager.UpdateParkedVehicles not found."); return; }

            Assembly moveIt = FindMoveIt();
            if (moveIt == null) { Debug.Log(Tag + "Move It not loaded; nothing to patch."); return; }

            Type actionType = moveIt.GetType("MoveIt.Action");
            selectionField = actionType == null ? null
                : actionType.GetField("selection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (selectionField == null)
                Debug.LogWarning(Tag + "MoveIt.Action.selection not found; mod will pass everything through.");

            var harmony = new Harmony(HarmonyId);
            var transpiler = new HarmonyMethod(typeof(Patcher), nameof(Transpiler));
            int count = 0;

            // Find every Move It method (including compiler-generated lambdas, e.g. ones
            // queued onto the simulation thread) that calls UpdateParkedVehicles.
            foreach (Type type in SafeGetTypes(moveIt))
            {
                foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                         BindingFlags.Instance | BindingFlags.Static |
                                                         BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters || !CallsTarget(m)) continue;
                    try
                    {
                        harmony.Patch(m, transpiler: transpiler);
                        count++;
                        Debug.Log(Tag + "Patched " + type.FullName + "." + m.Name);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(Tag + "Failed to patch " + type.FullName + "." + m.Name + ": " + e.Message);
                    }
                }
            }

            if (LogAllCallers)
                harmony.Patch(Target, prefix: new HarmonyMethod(typeof(Patcher), nameof(LogCaller)));

            Debug.Log(Tag + "Patched " + count + " Move It call site(s).");
            patched = true;
        }

        public static void Remove()
        {
            if (!patched) return;
            new Harmony(HarmonyId).UnpatchAll(HarmonyId);
            idGetters.Clear();
            patched = false;
        }

        // ---- The replacement call ------------------------------------------------

        // Same stack shape as the instance call (this + 4 floats), so the transpiler
        // can swap one for the other directly.
        public static void UpdateParkedVehiclesIfNeeded(VehicleManager vm, float minX, float minZ, float maxX, float maxZ)
        {
            if (SelectionIsOnlyPropsOrTrees()) return;
            vm.UpdateParkedVehicles(minX, minZ, maxX, maxZ);
        }

        static bool SelectionIsOnlyPropsOrTrees()
        {
            if (selectionField == null) return false;
            try
            {
                var selection = selectionField.GetValue(null) as IEnumerable;
                if (selection == null) return false;

                bool any = false;
                foreach (object inst in selection)
                {
                    if (inst == null) continue;
                    InstanceType t = GetId(inst).Type;
                    if (t != InstanceType.Prop && t != InstanceType.Tree) return false; // decals are props
                    any = true;
                }
                return any;
            }
            catch
            {
                // Anything unexpected (e.g. selection changed mid-read): behave like vanilla.
                return false;
            }
        }

        static InstanceID GetId(object inst)
        {
            Type type = inst.GetType();
            Func<object, InstanceID> getter;
            if (!idGetters.TryGetValue(type, out getter))
            {
                FieldInfo f = AccessTools.Field(type, "id");
                PropertyInfo p = f == null ? AccessTools.Property(type, "id") : null;
                if (f != null) getter = o => (InstanceID)f.GetValue(o);
                else if (p != null) getter = o => (InstanceID)p.GetValue(o, null);
                else throw new MissingMemberException(type.FullName, "id");
                idGetters[type] = getter;
            }
            return getter(inst);
        }

        // ---- Harmony plumbing ----------------------------------------------------

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && Equals(ins.operand, Target))
                {
                    ins.opcode = OpCodes.Call;     // keeps labels/blocks on the same instruction
                    ins.operand = Replacement;
                }
                yield return ins;
            }
        }

        static bool CallsTarget(MethodInfo m)
        {
            try
            {
                if (m.GetMethodBody() == null) return false;
                foreach (var ins in PatchProcessor.ReadMethodBody(m))
                    if ((ins.Key == OpCodes.Call || ins.Key == OpCodes.Callvirt) && Equals(ins.Value, Target))
                        return true;
            }
            catch { }
            return false;
        }

        static Assembly FindMoveIt()
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => { try { return a.GetType("MoveIt.MoveItTool") != null; } catch { return false; } });
        }

        static IEnumerable<Type> SafeGetTypes(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
        }

        static void LogCaller()
        {
            Debug.Log(Tag + "UpdateParkedVehicles called from:\n" + new StackTrace(1, false));
        }
    }
}
