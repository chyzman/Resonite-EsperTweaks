using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class HeldInput {
    static InputState? _lastReal;
    static InputState? _replay;

    internal static void Seen(InputState inputs) => Volatile.Write(ref _lastReal, inputs);

    internal static void Prepare() {
        var last = Volatile.Read(ref _lastReal);
        InputState? replay = null;
        if (last != null) {
            try { replay = Released(Copy(last)); } catch (Exception e) { EsperTweaks.LogWarning($"Recovery: couldn't hang on to your last input, so u might drift or float while the renderer's gone ({e.GetBaseException().Message})."); }
        }
        Volatile.Write(ref _replay, replay);
    }

    internal static void Replay(InputInterface input) {
        var replay = Volatile.Read(ref _replay);
        if (replay == null || Internals.InputToProcess(input) != null) return;
        Internals.ScheduleInput(input, replay);
    }

    static InputState Copy(InputState state) {
        var buffer = new byte[4 << 20];
        var packer = new MemoryPacker(buffer);
        state.Pack(ref packer);
        var length = packer.ComputeLength(buffer);
        var unpacker = new MemoryUnpacker(new ReadOnlySpan<byte>(buffer, 0, length), FreshObjects.Instance);
        var copy = new InputState();
        copy.Unpack(ref unpacker);
        return copy;
    }

    sealed class FreshObjects : IMemoryPackerEntityPool {
        public static readonly FreshObjects Instance = new();
        public T Borrow<T>() where T : class, IMemoryPackable, new() => new T();
        public void Return<T>(T value) where T : class, IMemoryPackable, new() { }
    }

    static InputState Released(InputState state) {
        if (state.mouse is { } mouse) {
            mouse.leftButtonState = mouse.rightButtonState = mouse.middleButtonState = mouse.button4State = mouse.button5State = false;
            mouse.directDelta = default;
            mouse.scrollWheelDelta = default;
        }
        if (state.keyboard is { } keyboard) {
            keyboard.typeDelta = null;
            keyboard.heldKeys = new HashSet<Key>();
            keyboard.compositionActive = false;
            keyboard.compositionText = null;
        }
        if (state.window is { } window) {
            window.resolutionSettingsApplied = false;
            window.dragAndDropEvent = null!;
        }
        if (state.vr?.controllers is { } controllers)
            foreach (var controller in controllers) ZeroInputs(controller, typeof(VR_ControllerState));
        if (state.gamepads is { } gamepads)
            foreach (var gamepad in gamepads) ZeroInputs(gamepad, typeof(object));
        if (state.touches != null) state.touches = new List<TouchState>();
        return state;
    }

    static void ZeroInputs(object target, Type keepFrom) {
        for (var type = target.GetType(); type != null && type != keepFrom; type = type.BaseType)
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
                if (field.FieldType == typeof(bool)) field.SetValue(target, false);
                else if (field.FieldType == typeof(float)) field.SetValue(target, 0f);
                else if (field.FieldType == typeof(RenderVector2)) field.SetValue(target, default(RenderVector2));
            }
    }
}
