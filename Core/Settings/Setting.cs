using System;
using System.Collections.Generic;

namespace EsperTweaks.Core.Settings;
abstract class Setting {
    public string Key = "";
    public string Section = "";
    public string Label = "";
    public string? Note; 
    public Setting<bool>[] ShownWhen = Array.Empty<Setting<bool>>();
    public bool RendererRestart;

    public event Action? Changed;
    protected void RaiseChanged() => Changed?.Invoke();

    internal abstract void Load(ISettingsStore store);

    public string Description => Note == null ? Label : $"{Label} ({Note})";
}

sealed class Setting<T> : Setting where T : struct {
    public T Default;
    public float Min, Max;
    public string Format = "";

    public T Value { get; internal set; }

    internal override void Load(ISettingsStore store) {
        var value = store.Get(this);
        if (EqualityComparer<T>.Default.Equals(value, Value)) return;
        Value = value;
        RaiseChanged();
    }
}
