using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EsperTweaks.Core.Patching;
using FrooxEngine;
using HarmonyLib;
using ResoniteLink;

namespace EsperTweaks.Fixes.Link;

// ResoniteLink fixes for member writes and batch handling
static class LinkWrites {
    [HarmonyPatch(typeof(ResoniteLinkTranslator), nameof(ResoniteLinkTranslator.CanProcessSlot))]
    static class NoSlot {
        static bool Prefix(FrooxEngine.Slot slot, ref bool __result) {
            if (slot != null) return true;
            __result = true;
            return false;
        }
    }
    
    [HarmonyPatch(typeof(ResoniteLinkTranslator), nameof(ResoniteLinkTranslator.WriteMemberData))]
    static class Members {
        const string MethodPrefix = "method:";

        static bool Prefix(ResoniteLinkTranslator __instance, Member linkMember, ISyncMember member) {
            if (linkMember is not Reference reference) return true;
            if (member is ISyncDelegate && reference.TargetType?.StartsWith(MethodPrefix, StringComparison.Ordinal) == true) {
                Claim(__instance, linkMember, member);
                SetDelegate(__instance, reference, member, reference.TargetType.Substring(MethodPrefix.Length));
                return false;
            }
            if (member is IField field && member is not ISyncRef && string.IsNullOrEmpty(reference.TargetID)) {
                Claim(__instance, linkMember, member);
                field.BoxedValue = (field.ValueType.IsValueType ? Activator.CreateInstance(field.ValueType) : null)!;
                return false;
            }
            return true;
        }

        static void Claim(ResoniteLinkTranslator translator, Member linkMember, ISyncMember member) {
            if (!string.IsNullOrEmpty(linkMember.ID)) translator.References.EnsureReference(linkMember.ID, member);
        }

        static void SetDelegate(ResoniteLinkTranslator translator, Reference reference, ISyncMember member, string methodName) {
            var target = translator.References.ResolveReference(reference.TargetID)
                ?? throw new InvalidOperationException($"Delegate target {reference.TargetID} doesn't exist");
            var delegateType = PatchTools.GenericBase(member.GetType(), typeof(SyncDelegate<>))!.GetGenericArguments()[0];
            var made = Methods(target.GetType(), methodName)
                .Select(m => Delegate.CreateDelegate(delegateType, target, m, throwOnBindFailure: false))
                .FirstOrDefault(d => d != null)
                ?? throw new InvalidOperationException($"{target.GetType().Name} has no method {methodName} that fits {delegateType.Name}");
            var trySet = member.GetType().GetMethod("TrySet", new[] { typeof(Delegate) })!;
            if (!(bool)trySet.Invoke(member, new object[] { made })!)
                throw new InvalidOperationException($"The game refused {methodName} for this delegate (it has to be a [SyncMethod])");
        }

        static IEnumerable<MethodInfo> Methods(Type type, string name) {
            for (var t = type; t != null; t = t.BaseType)
                foreach (var m in t.GetMethods(AccessTools.allDeclared))
                    if (m.Name == name) yield return m;
        }
    }

    [HarmonyPatch(typeof(ResoniteLinkService), "HandleMessageSynchronously")]
    static class BatchOrder {
        static readonly Action<ResoniteLinkService, Message, BatchResponse?, ResoniteLinkUpdateContext?> Handle =
            AccessTools.MethodDelegate<Action<ResoniteLinkService, Message, BatchResponse?, ResoniteLinkUpdateContext?>>(
                AccessTools.Method(typeof(ResoniteLinkService), "HandleMessageSynchronously"));

        static bool Prefix(ResoniteLinkService __instance, Message message, ResoniteLinkUpdateContext? context) {
            if (message is not DataModelOperationBatch batch || context != null) return true;
            var response = new BatchResponse { Responses = new List<Response>() };
            var shared = new ResoniteLinkUpdateContext(__instance.Translator);
            foreach (var operation in batch.Operations) Handle(__instance, operation, response, shared);
            try {
                shared.ProcessDeferredOperations();
                response.Success = true;
            } catch (Exception e) {
                EsperTweaks.LogWarning($"Link: a batch's reference writes blew up after its edits went through: {e.GetBaseException().Message}");
                response.Success = false;
                response.ErrorInfo = "Deferred reference writes failed: " + e.GetBaseException().Message;
            }
            LinkInvoke.Answer(__instance, batch, response, null);
            return false;
        }
    }
}
