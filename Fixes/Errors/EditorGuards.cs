using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Fixes.Errors;

static class EditorGuards {
    [HarmonyPatch(typeof(BagEditor), "BuildBagItem")]
    static class BagRowWithoutCanvas {
        static bool Prefix(Slot root) {
            if (root.GetComponentInParents<Canvas>() != null) return true;
            root.AttachComponent<HorizontalLayout>().Spacing.Value = 4f;
            return false;
        }
    }

    [HarmonyPatch]
    static class BagRowAfterDestroy {
        static MethodBase TargetMethod() => PatchTools.Lambdas(typeof(BagEditor), "<Target_ElementAdded>").First();

        static bool Prefix(object __instance) =>
            Traverse.Create(__instance).Field("<>4__this").GetValue() is BagEditor { IsRemoved: false, Slot.IsRemoved: false };
    }

    [HarmonyPatch]
    static class ListEditorAdd {
        static readonly Action<ListEditor, ISyncList, int, ISyncMember, Slot> BuildListItem =
            AccessTools.MethodDelegate<Action<ListEditor, ISyncList, int, ISyncMember, Slot>>(AccessTools.Method(typeof(ListEditor), "BuildListItem"));

        static MethodBase TargetMethod() => PatchTools.Lambdas(typeof(ListEditor), "<Target_ElementsAdded>").First();

        static bool Prefix(object __instance) {
            var closure = Traverse.Create(__instance);
            var editor = closure.Field("<>4__this").GetValue<ListEditor>();
            var list = closure.Field("list").GetValue<ISyncList>();
            var startIndex = closure.Field("startIndex").GetValue<int>();
            var count = closure.Field("count").GetValue<int>();
            var elements = closure.Field("elements").GetValue<List<ISyncMember>>();
            if (editor == null || list == null || elements == null) return true;
            if (!editor.IsRemoved && !editor.Slot.IsRemoved && list.Count != 0) {
                var slot = editor.Slot;
                for (var i = slot.ChildrenCount - 1; i >= startIndex; i--) slot[i].OrderOffset += count;
                for (var j = 0; j < elements.Count; j++) {
                    if (elements[j] == null || elements[j].IsRemoved) continue;
                    var row = slot.AddSlot("Element");
                    row.OrderOffset = startIndex + j;
                    BuildListItem(editor, list, startIndex + j, elements[j], row);
                }
            }
            Pool.Return(ref elements);
            closure.Field("elements").SetValue(null);
            return false;
        }
    }
}
