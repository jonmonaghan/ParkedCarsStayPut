using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Debug = UnityEngine.Debug;

namespace ParkedCarsStayPut
{
    // Move It's MoveItTool.UpdateAreas() begins with:
    //
    //     HashSet<Bounds> merged = areasToUpdate;          // same object, not a copy
    //     merged.UnionWith(areasToQuickUpdate);            // so this also fills areasToUpdate
    //     ...
    //     bool full = areasToUpdate.Count() != 0;          // therefore always true
    //
    // Props/trees/decals are meant to use the "quick" list, but the aliasing turns every
    // update into a "full" one, and the full path refreshes parked cars. This patch makes
    // the first line copy the set, so "full" is only true when a building or network
    // actually queued a full update. Nothing else in Move It is touched.
    internal static class Patcher
    {
        const string HarmonyId = "jonathanmonaghan.parkedcarsstayput";
        const string Tag = "[ParkedCarsStayPut] ";

        // Set to true, rebuild, and check output_log.txt to see every caller of
        // VehicleManager.UpdateParkedVehicles (for diagnosing leftover shuffling).
        const bool LogAllCallers = false;

        static bool patched;
        static Type moveItToolType;

        public static void Apply()
        {
            if (patched) return;

            Assembly moveIt = FindMoveIt();
            if (moveIt == null) { Debug.Log(Tag + "Move It not loaded; nothing to patch."); return; }

            moveItToolType = moveIt.GetType("MoveIt.MoveItTool");
            MethodInfo updateAreas = moveItToolType == null ? null : AccessTools.Method(moveItToolType, "UpdateAreas");
            if (updateAreas == null) { Debug.LogWarning(Tag + "MoveItTool.UpdateAreas not found; nothing patched."); return; }

            var harmony = new Harmony(HarmonyId);
            harmony.Patch(updateAreas, transpiler: new HarmonyMethod(typeof(Patcher), nameof(UpdateAreasTranspiler)));

            if (LogAllCallers)
            {
                MethodInfo target = AccessTools.Method(typeof(VehicleManager), "UpdateParkedVehicles",
                    new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
                if (target != null)
                    harmony.Patch(target, prefix: new HarmonyMethod(typeof(Patcher), nameof(LogCaller)));
            }

            patched = true;
        }

        public static void Remove()
        {
            if (!patched) return;
            new Harmony(HarmonyId).UnpatchAll(HarmonyId);
            patched = false;
        }

        static IEnumerable<CodeInstruction> UpdateAreasTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            FieldInfo areasToUpdate = AccessTools.Field(moveItToolType, "areasToUpdate");
            ConstructorInfo copyCtor = typeof(HashSet<UnityEngine.Bounds>)
                .GetConstructor(new[] { typeof(IEnumerable<UnityEngine.Bounds>) });

            var result = new List<CodeInstruction>(list.Count + 1);
            bool done = false;

            for (int i = 0; i < list.Count; i++)
            {
                result.Add(list[i]);

                // "merged = this.areasToUpdate;"  ->  ldfld areasToUpdate, stloc merged
                // Insert "new HashSet<Bounds>(...)" between the two to make it a copy.
                if (!done && areasToUpdate != null && copyCtor != null
                    && list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, areasToUpdate)
                    && i + 1 < list.Count && IsStloc(list[i + 1].opcode))
                {
                    result.Add(new CodeInstruction(OpCodes.Newobj, copyCtor));
                    done = true;
                }
            }

            Debug.Log(Tag + (done
                ? "Patched MoveItTool.UpdateAreas (area set is now copied before merging)."
                : "UpdateAreas pattern not found (already fixed upstream, or code changed); left unchanged."));

            return result;
        }

        static bool IsStloc(OpCode op)
        {
            return op == OpCodes.Stloc || op == OpCodes.Stloc_S
                || op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1
                || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3;
        }

        static Assembly FindMoveIt()
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => { try { return a.GetType("MoveIt.MoveItTool") != null; } catch { return false; } });
        }

        static void LogCaller()
        {
            Debug.Log(Tag + "UpdateParkedVehicles called from:\n" + new StackTrace(1, false));
        }
    }
}
