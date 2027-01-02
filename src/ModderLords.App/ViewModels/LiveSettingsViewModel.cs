using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.Core.Profiles;
using ModderLords.Coop.Live;
using ModderLords.App.Localization;

namespace ModderLords.App.ViewModels;

/// <summary>
/// One setting in the editor. Value is always the wire text; BoolValue is a typed view over it for the CheckBox.
/// Original = what the server last reported (or the cached copy); OverrideValue = the host override stored for
/// the profile. Live, edits are measured against the server value; offline, against the override (or the cache).
/// </summary>
public partial class LivePropertyVm : ObservableObject
{
    public string Id { get; }
    public string DisplayName { get; }
    public string? Hint { get; }
    public string Kind { get; private set; }
    public bool Editable { get; private set; }
    public bool RequireRestart { get; private set; }
    public List<string> Choices { get; private set; } = new();
    public double? Min { get; private set; }
    public double? Max { get; private set; }

    public bool IsBool => Editable && Kind == "bool";
    public bool IsEnum => Editable && Kind == "enum";
    public bool IsText => Editable && !IsBool && !IsEnum;
    public bool IsReadOnly => !Editable;
    public string RangeText => Min is not null && Max is not null ? $"{Min:0.###} to {Max:0.###}" : "";
    public string KindText => Editable ? Kind : Kind + Loc.T(" (not editable here)");
    public string ToolTip => (string.IsNullOrWhiteSpace(Hint) ? Id : Hint + "\n(" + Id + ")") + (RequireRestart ? Loc.T("\nThe mod says this one needs a restart to take effect.") : "");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(BoolValue), nameof(Error), nameof(HasError))]
    private string _value = "";

    /// <summary>What the server last reported (or the cached copy of it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(Baseline))]
    private string _original = "";

    /// <summary>The host override stored for this profile, re-applied at every launch; null = none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(Baseline), nameof(HasOverride), nameof(OverrideTip))]
    private string? _overrideValue;

    /// <summary>Offline: edits are compared against the override (else the cache); live: against the server value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(Baseline))]
    private bool _offlineMode;

    public string Baseline => OfflineMode ? OverrideValue ?? Original : Original;
    public bool IsDirty => Editable && !string.Equals(Value, Baseline, StringComparison.Ordinal);
    public bool HasOverride => OverrideValue is not null;
    public string OverrideTip => OverrideValue is null ? "" : Loc.F("Host override {0}, re-applied at every launch. Server/cached value: {1}", OverrideValue, Original);

    public bool BoolValue
    {
        get => string.Equals(Value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    public string? Error
    {
        get
        {
            if (!Editable || !IsDirty) return null;
            switch (Kind)
            {
                case "int":
                    if (!long.TryParse(Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return "whole number expected";
                    if (Min is not null && l < Min) return $"below {Min:0}";
                    if (Max is not null && l > Max) return $"above {Max:0}";
                    return null;
                case "float":
                    if (!double.TryParse(Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return "number expected (use a dot for decimals)";
                    if (Min is not null && d < Min) return $"below {Min:0.###}";
                    if (Max is not null && d > Max) return $"above {Max:0.###}";
                    return null;
                case "enum":
                    return Choices.Contains(Value) ? null : "not one of the choices";
                default:
                    return null;
            }
        }
    }
    public bool HasError => Error is not null;

    public LivePropertyVm(LiveSettingsProperty p, string? overrideValue, bool offline)
    {
        Id = p.Id;
        DisplayName = string.IsNullOrWhiteSpace(p.DisplayName) ? p.Id : p.DisplayName;
        Hint = p.Hint;
        Kind = p.Kind;
        _offlineMode = offline;
        _overrideValue = overrideValue;
        Update(p, overrideValue, offline);
        Value = Baseline;
    }

    /// <summary>A fresh description (server or cache): keep an unsaved edit, otherwise follow the baseline.</summary>
    public void Update(LiveSettingsProperty p, string? overrideValue, bool offline)
    {
        Kind = p.Kind; Editable = p.Editable; RequireRestart = p.RequireRestart;
        Choices = p.Choices ?? new List<string>();
        Min = p.Min; Max = p.Max;
        var wasDirty = IsDirty;
        OfflineMode = offline;
        OverrideValue = overrideValue;
        Original = p.Value ?? "";
        if (!wasDirty) Value = Baseline;
        OnPropertyChanged(nameof(IsBool)); OnPropertyChanged(nameof(IsEnum)); OnPropertyChanged(nameof(IsText)); OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(RangeText)); OnPropertyChanged(nameof(KindText)); OnPropertyChanged(nameof(Choices)); OnPropertyChanged(nameof(ToolTip));
    }

    public void Revert() => Value = Baseline;
}

public sealed class LiveGroupVm
{
    public string Name { get; }
    public ObservableCollection<LivePropertyVm> Properties { get; } = new();
    public LiveGroupVm(string name) => Name = name;
}

/// <summary>One settings object (one mod's MCM settings or one plain settings class) with its groups.</summary>
public partial class LiveObjectVm : ObservableObject
{
    public string SettingsId { get; }
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _subtitle = "";
    [ObservableProperty] private int _overrideCount;
    public ObservableCollection<LiveGroupVm> Groups { get; } = new();
    public IEnumerable<LivePropertyVm> AllProperties => Groups.SelectMany(g => g.Properties);
    public int DirtyCount => AllProperties.Count(p => p.IsDirty);
    public bool IsStatic => SettingsId.StartsWith("static:", StringComparison.Ordinal);

    public LiveObjectVm(string settingsId) => SettingsId = settingsId;

    public void Update(LiveSettingsObject o, SettingsOverrides overrides, bool offline)
    {
        DisplayName = string.IsNullOrWhiteSpace(o.DisplayName) ? o.SettingsId : o.DisplayName;
        var editable = o.Groups.Sum(g => g.Properties.Count(p => p.Editable));
        Subtitle = $"{o.PropertyCount} setting(s), {editable} editable" + (IsStatic ? " · mod's own settings" : " · MCM") + (o.Folder is null ? "" : $" · {o.Folder}");

        // Rebuild groups in place so the selection and any unsent edits survive a rewrite of settings.json.
        var existing = AllProperties.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var newGroups = new List<LiveGroupVm>();
        foreach (var g in o.Groups)
        {
            var gv = new LiveGroupVm(string.IsNullOrWhiteSpace(g.Name) ? "General" : g.Name);
            foreach (var p in g.Properties)
            {
                var ov = overrides.Get(o.SettingsId, p.Id);
                if (existing.TryGetValue(p.Id, out var pv)) pv.Update(p, ov, offline);
                else pv = new LivePropertyVm(p, ov, offline);
                gv.Properties.Add(pv);
            }
            newGroups.Add(gv);
        }
        var same = newGroups.Count == Groups.Count && newGroups.Zip(Groups).All(t => t.First.Name == t.Second.Name && t.First.Properties.SequenceEqual(t.Second.Properties));
        if (!same)
        {
            Groups.Clear();
            foreach (var g in newGroups) Groups.Add(g);
        }
        RefreshOverrideCount();
        OnPropertyChanged(nameof(DirtyCount));
    }

    public void RefreshOverrideCount() => OverrideCount = AllProperties.Count(p => p.HasOverride);
}

/// <summary>
/// The Mod settings tab. Live (server running, Settings sync on): mirrors the server's settings from the live
/// directory and sends edits back. Offline: shows the last description the server reported (cache) and edits the
/// host overrides that the launcher stages at the next launch. Everything UI-facing runs on the dispatcher.
/// </summary>
/// <summary>One preset button on the Host tab.</summary>
public sealed class HostPresetVm
{
    public HostPresetVm(string setId, string setName, string name) { SetId = setId; SetName = setName; Name = name; }
    public string SetId { get; }
    public string SetName { get; }
    public string Name { get; }
}

/// <summary>A mod's presets on the Host tab (Retinues 2.0: Default, Freeform, Realistic).</summary>
public sealed class HostPresetSetVm
{
    public HostPresetSetVm(LivePresetSet set)
    {
        Id = set.Id;
        DisplayName = set.DisplayName;
        foreach (var n in set.Names) Presets.Add(new HostPresetVm(set.Id, set.DisplayName, n));
    }
    public string Id { get; }
    public string DisplayName { get; }
    public List<HostPresetVm> Presets { get; } = new();
}

/// <summary>One choice of the Host tab's offline-aging list.</summary>
public sealed record OfflineAgingChoice(string Value, string Label);

public partial class LiveSettingsViewModel : ObservableObject
{
    private LiveSettingsClient? _client;
    private LiveSettingsDocument? _last;
    private string _profileName = "default";
    private SettingsOverrides _overrides = new();
    private string? _liveDir;
    private bool _ackLogged;

    public ObservableCollection<LiveObjectVm> Objects { get; } = new();

    [ObservableProperty] private LiveObjectVm? _selectedObject;
    [ObservableProperty] private string _statusText = "Server not running.";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand))]
    private bool _isLive;
    /// <summary>Tab gate: live, or something cached/overridden to edit offline.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand))]
    private bool _isEnabled;
    [ObservableProperty] private string _gateHint = "Available once the server has run with Settings sync on (Server tab).";
    [ObservableProperty] private string _modeText = "Offline";
    [ObservableProperty] private string _applyReport = "";
    [ObservableProperty] private bool _isBusy;

    // ---- ModderLords' own server options (Host tab) ---------------------------------------------------------

    /// <summary>The compat module's ModderLordsSettings, as the static settings source names it. Shown on the Host tab, not here.</summary>
    public const string OwnSettingsId = "static:ModderLords.CompatSync.Coop:ModderLords.CompatSync.Coop.ModderLordsSettings";

    [ObservableProperty] private bool _freezeOfflinePlayers;
    /// <summary>ModderLordsSettings.OfflineAging, by the scope's name (Off, Self, Family, Party, Clan).</summary>
    [ObservableProperty] private string _offlineAging = "Off";
    [ObservableProperty] private bool _protectPlayerKingdoms;
    /// <summary>ModderLordsSettings.AwaySummary: on unless the host turned it off.</summary>
    [ObservableProperty] private bool _awaySummary = true;
    [ObservableProperty] private bool _protectFromRebellions;
    [ObservableProperty] private bool _bothPerks;
    [ObservableProperty] private string _hostOptionsReport = "";

    /// <summary>The choices for <see cref="OfflineAging"/>; Value is the server's enum name.</summary>
    public IReadOnlyList<OfflineAgingChoice> OfflineAgingChoices { get; } = new[]
    {
        new OfflineAgingChoice("Off", Loc.T("Off: everyone ages")),
        new OfflineAgingChoice("Self", Loc.T("Their own hero")),
        new OfflineAgingChoice("Family", Loc.T("Their hero, spouse and children")),
        new OfflineAgingChoice("Party", Loc.T("Their hero and the heroes in their party")),
        new OfflineAgingChoice("Clan", Loc.T("Their hero and their whole clan")),
    };

    /// <summary>Server value, else stored override, else off.</summary>
    private void LoadOwnOptions(LiveSettingsDocument? doc)
    {
        var server = doc?.Objects.FirstOrDefault(o => o.SettingsId == OwnSettingsId)?.Groups.SelectMany(g => g.Properties).ToList();
        bool Read(string id) =>
            string.Equals(_overrides.Get(OwnSettingsId, id) ?? server?.FirstOrDefault(x => x.Id == id)?.Value, "true", StringComparison.OrdinalIgnoreCase);
        FreezeOfflinePlayers = Read(nameof(FreezeOfflinePlayers));
        var aging = _overrides.Get(OwnSettingsId, nameof(OfflineAging)) ?? server?.FirstOrDefault(x => x.Id == nameof(OfflineAging))?.Value;
        OfflineAging = OfflineAgingChoices.FirstOrDefault(c => string.Equals(c.Value, aging, StringComparison.OrdinalIgnoreCase))?.Value ?? "Off";
        var away = _overrides.Get(OwnSettingsId, nameof(AwaySummary)) ?? server?.FirstOrDefault(x => x.Id == nameof(AwaySummary))?.Value;
        AwaySummary = !string.Equals(away, "false", StringComparison.OrdinalIgnoreCase);
        ProtectPlayerKingdoms = Read(nameof(ProtectPlayerKingdoms));
        ProtectFromRebellions = Read(nameof(ProtectFromRebellions));
        BothPerks = Read(nameof(BothPerks));
        _hostOptionsLoaded = HostOptionValues();
    }

    /// <summary>The Host tab's options as loaded or last applied, so the change log names only what the host changed.</summary>
    private Dictionary<string, string> _hostOptionsLoaded = new(StringComparer.Ordinal);

    private Dictionary<string, string> HostOptionValues() => new(StringComparer.Ordinal)
    {
        [nameof(FreezeOfflinePlayers)] = FreezeOfflinePlayers ? "true" : "false",
        [nameof(OfflineAging)] = OfflineAging,
        [nameof(AwaySummary)] = AwaySummary ? "true" : "false",
        [nameof(ProtectPlayerKingdoms)] = ProtectPlayerKingdoms ? "true" : "false",
        [nameof(ProtectFromRebellions)] = ProtectFromRebellions ? "true" : "false",
        [nameof(BothPerks)] = BothPerks ? "true" : "false",
    };

    /// <summary>Stores the Host tab's options as overrides (applied at every launch) and, while the server runs, sends them live.</summary>
    [RelayCommand]
    private async Task ApplyHostOptions()
    {
        var values = HostOptionValues();
        var changed = values.Where(v => _hostOptionsLoaded.GetValueOrDefault(v.Key) != v.Value).Select(v => $"{OwnSettingsId}.{v.Key}").ToList();
        _overrides.Set(OwnSettingsId, values);
        try { SettingsOverridesStore.Save(_profileName, _overrides); }
        catch (Exception ex) { HostOptionsReport = Loc.T("Not saved: ") + ex.Message; return; }
        ProfileChangeLog.SettingsChanged(_profileName, "host options", changed, WhenApplied);
        _hostOptionsLoaded = values;
        if (_client is null) { HostOptionsReport = Loc.F("Saved for '{0}'; applied when the server next starts.", _profileName); return; }
        HostOptionsReport = Loc.T("Sending to the server…");
        try
        {
            var ack = await _client.ApplyAsync(OwnSettingsId, values, TimeSpan.FromSeconds(15));
            HostOptionsReport = ack is null ? Loc.T("Saved, but the server did not answer within 15 s; it applies at the next start.")
                : ack.Ok ? Loc.T("Applied on the server now, and saved for every launch.") : Loc.T("Saved; the server refused it live: ") + ack.Report;
            Log?.Invoke($"host options: {HostOptionsReport}");
        }
        catch (Exception ex) { HostOptionsReport = Loc.T("Saved; live apply failed: ") + ex.Message; }
    }

    // ---- mods' presets (Host tab) ----------------------------------------------------------------------------

    /// <summary>Presets the server's mods offer (live or from the last run); applying one needs the server running.</summary>
    public ObservableCollection<HostPresetSetVm> HostPresetSets { get; } = new();
    [ObservableProperty] private string _hostPresetsReport = "";

    /// <summary>Asks before a preset rewrites a mod's settings for everyone. Replaced in tests, which have no message box.</summary>
    public Func<string, bool> Confirm { get; set; } = message =>
        System.Windows.MessageBox.Show(message, Loc.T("Apply preset"), System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.OK;

    private void LoadPresets(LiveSettingsDocument? doc)
    {
        var sets = doc?.Presets ?? new List<LivePresetSet>();
        var same = sets.Count == HostPresetSets.Count && sets.Zip(HostPresetSets, (a, b) => a.Id == b.Id && a.Names.SequenceEqual(b.Presets.Select(p => p.Name))).All(x => x);
        if (same) return;
        HostPresetSets.Clear();
        foreach (var set in sets.Where(s => s.Names.Count > 0)) HostPresetSets.Add(new HostPresetSetVm(set));
    }

    private bool CanApplyPreset(HostPresetVm? preset) => preset is not null && _client is not null && !IsBusy;

    /// <summary>Asks the running server to apply a mod's preset; the mod saves it and the settings sync sends it to players.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyPreset))]
    private async Task ApplyPreset(HostPresetVm? preset)
    {
        if (preset is null || _client is null) return;
        if (!Confirm(Loc.F("Apply the {0} preset of {1} on the server?\n\nIt rewrites every {1} setting, and in co-op those are every player's rules. Players get them within a few seconds.", preset.Name, preset.SetName))) return;
        IsBusy = true;
        ApplyPresetCommand.NotifyCanExecuteChanged();
        HostPresetsReport = Loc.T("Sending to the server…");
        try
        {
            var ack = await _client.ApplyPresetAsync(preset.SetId, preset.Name, TimeSpan.FromSeconds(15));
            HostPresetsReport = ack is null ? Loc.T("No answer from the server within 15 s. Is the ModderLords.Compat module loaded?")
                : (ack.Ok ? "" : Loc.T("Failed: ")) + ack.Report;
            Log?.Invoke($"preset {preset.SetName} {preset.Name}: {(ack is null ? "no ack" : (ack.Ok ? "ok, " : "FAILED, ") + ack.Report)}");
        }
        catch (Exception ex) { HostPresetsReport = ex.Message; }
        finally
        {
            IsBusy = false;
            ApplyPresetCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Console sink for tool lines (set by the main view model).</summary>
    public Action<string>? Log { get; set; }

    // ---- lifecycle ----------------------------------------------------------------------------------------

    /// <summary>Profile chosen in the launcher (not while the server runs): load its cache and overrides for offline editing.</summary>
    public void OnProfileSelected(string profileName)
    {
        if (IsLive) return;
        _profileName = profileName;
        _overrides = SettingsOverridesStore.Load(profileName);
        Objects.Clear();
        SelectedObject = null;
        ApplyReport = "";
        var cache = SettingsOverridesStore.LoadCache(profileName);
        if (cache is not null) Merge(cache, offline: true);
        else LoadOwnOptions(null);
        UpdateOfflineState();
    }

    private void UpdateOfflineState()
    {
        IsLive = false;
        ModeText = Loc.T("Offline");
        var has = Objects.Count > 0;
        IsEnabled = has || !_overrides.IsEmpty;
        if (has)
        {
            StatusText = Loc.F("Server not running: editing host overrides for '{0}'; they apply at the next launch. Values shown are from {1}.", _profileName, (_last?.WrittenAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "the last run"))
                         + (_overrides.IsEmpty ? "" : Loc.F(" {0} override(s) stored.", _overrides.Count));
            GateHint = Loc.T("Editing overrides offline.");
        }
        else
        {
            StatusText = Loc.T("Server not running. Launch once with Settings sync on and the settings it reports become editable here, live and offline.");
            GateHint = StatusText;
        }
    }

    public void OnLaunched(string? liveDir, bool settingsSync, string profileName)
    {
        Detach();
        _profileName = profileName;
        _overrides = SettingsOverridesStore.Load(profileName);
        _ackLogged = false;
        ApplyReport = "";
        if (!settingsSync || liveDir is null)
        {
            IsLive = false;
            ModeText = Loc.T("Offline");
            IsEnabled = Objects.Count > 0 || !_overrides.IsEmpty;
            StatusText = Loc.T("Settings sync is off in this profile; turn it on in the Server tab and restart the server to edit mod settings live.");
            GateHint = StatusText;
            return;
        }
        _liveDir = liveDir;
        IsEnabled = true;
        IsLive = true;
        ModeText = Loc.T("Live");
        StatusText = Loc.T("Waiting for the server's settings… (they appear once the ModderLords.Compat module has loaded, usually within a minute of launch)");
        GateHint = Loc.T("Live while the server runs.");
        foreach (var p in Objects.SelectMany(o => o.AllProperties)) p.OfflineMode = false;
        _client = new LiveSettingsClient(liveDir);
        ApplyPresetCommand.NotifyCanExecuteChanged();
        _client.Changed += doc => Application.Current?.Dispatcher.BeginInvoke(() => OnDocument(doc));
        var initial = _client.Read();
        if (initial is not null) OnDocument(initial);
    }

    public void OnStopped()
    {
        Detach();
        foreach (var p in Objects.SelectMany(o => o.AllProperties)) p.OfflineMode = true;
        UpdateOfflineState();
        ApplyCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        ClearOverridesCommand.NotifyCanExecuteChanged();
    }

    private void Detach()
    {
        _client?.Dispose();
        _client = null;
        ApplyPresetCommand.NotifyCanExecuteChanged();
    }

    // ---- documents ----------------------------------------------------------------------------------------

    private void OnDocument(LiveSettingsDocument? doc)
    {
        if (doc is null) return;
        Merge(doc, offline: false);
        try { SettingsOverridesStore.SaveCache(_profileName, doc); } catch (Exception ex) { Log?.Invoke("mod settings: cache write failed: " + ex.Message); }
        IsLive = _client is not null;
        ModeText = Loc.T("Live");
        StatusText = Loc.F("Live, {0} settings object(s), updated {1:HH:mm:ss}", Objects.Count, doc.WrittenAt.ToLocalTime()) + (_overrides.IsEmpty ? "" : Loc.F("; {0} override(s) stored for this profile", _overrides.Count));
        LogOverridesAckOnce();
        ApplyCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        ClearOverridesCommand.NotifyCanExecuteChanged();
    }

    private void Merge(LiveSettingsDocument doc, bool offline)
    {
        _last = doc;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        LoadOwnOptions(doc);
        LoadPresets(doc);
        foreach (var o in doc.Objects)
        {
            if (o.SettingsId == OwnSettingsId) continue;   // the Host tab shows these
            seen.Add(o.SettingsId);
            var vm = Objects.FirstOrDefault(v => v.SettingsId == o.SettingsId);
            if (vm is null) { vm = new LiveObjectVm(o.SettingsId); Objects.Add(vm); }
            vm.Update(o, _overrides, offline);
        }
        for (var i = Objects.Count - 1; i >= 0; i--)
            if (!seen.Contains(Objects[i].SettingsId)) Objects.RemoveAt(i);
        SelectedObject ??= Objects.FirstOrDefault();
    }

    private void LogOverridesAckOnce()
    {
        if (_ackLogged || _liveDir is null || _overrides.IsEmpty) return;
        var ack = SettingsOverridesStore.ReadAck(_liveDir);
        if (ack is null || ack.Applied.Count == 0) return;
        _ackLogged = true;
        foreach (var a in ack.Applied) Log?.Invoke($"override {a.SettingsId}: {a.Report}; {a.Persisted}");
        Log?.Invoke($"{ack.Applied.Count} override(s) applied at start" + (ack.Pending.Count > 0 ? $", {ack.Pending.Count} pending (settings object not created yet): {string.Join(", ", ack.Pending)}" : ""));
    }

    partial void OnSelectedObjectChanged(LiveObjectVm? value)
    {
        ApplyReport = "";
        ApplyCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        ClearOverridesCommand.NotifyCanExecuteChanged();
    }

    // ---- commands -----------------------------------------------------------------------------------------

    private bool CanApply() => !IsBusy && SelectedObject is not null && (IsLive || IsEnabled);
    private bool CanClear() => !IsBusy && SelectedObject is not null && _overrides.Objects.ContainsKey(SelectedObject.SettingsId);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task Apply()
    {
        var obj = SelectedObject;
        if (obj is null) return;
        var dirty = obj.AllProperties.Where(p => p.IsDirty).ToList();
        if (dirty.Count == 0) { ApplyReport = Loc.T("Nothing changed."); return; }
        var bad = dirty.Where(p => p.HasError).ToList();
        if (bad.Count > 0) { ApplyReport = Loc.T("Fix first: ") + string.Join(", ", bad.Select(p => $"{p.DisplayName} ({p.Error})")); return; }
        var values = dirty.ToDictionary(p => p.Id, p => p.Value.Trim(), StringComparer.Ordinal);

        if (_client is null)
        {
            // Offline: the override is the deliverable; the module applies it at the next launch.
            StoreOverrides(obj, values);
            ApplyReport = Loc.F("Saved {0} override(s) for '{1}'; applied when the server next starts.", values.Count, _profileName);
            Log?.Invoke($"mod settings: {values.Count} override(s) stored for {obj.SettingsId} (offline)");
            UpdateOfflineState();
            return;
        }

        IsBusy = true;
        ApplyCommand.NotifyCanExecuteChanged();
        ApplyReport = Loc.F("Sending {0} change(s)…", dirty.Count);
        try
        {
            var ack = await _client.ApplyAsync(obj.SettingsId, values, TimeSpan.FromSeconds(15));
            if (ack is null)
            {
                ApplyReport = Loc.T("No answer from the server within 15 s. Is the ModderLords.Compat module loaded? (Console: look for [ModderLords.Compat] lines.)");
                Log?.Invoke($"live apply {obj.SettingsId}: no ack");
                return;
            }
            var restart = dirty.Any(p => p.RequireRestart) ? " Some of these are marked restart-required by the mod." : "";
            ApplyReport = (ack.Ok ? Loc.T("Applied: ") : Loc.T("Failed: ")) + ack.Report + (ack.Persisted is null ? "" : "; " + ack.Persisted) + Loc.T(". Players receive it on the next sync tick; also stored as a host override for this profile.") + restart;
            Log?.Invoke($"live apply {obj.SettingsId}: {(ack.Ok ? "ok" : "FAILED")}, {ack.Report}" + (ack.Persisted is null ? "" : $", {ack.Persisted}"));
            if (ack.Ok)
            {
                foreach (var p in dirty) p.Original = p.Value.Trim();
                StoreOverrides(obj, values);
            }
        }
        catch (Exception ex) { ApplyReport = ex.Message; }
        finally
        {
            IsBusy = false;
            ApplyCommand.NotifyCanExecuteChanged();
            RevertCommand.NotifyCanExecuteChanged();
            ClearOverridesCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The settings whose stored value these would change, as settingsId.property.</summary>
    private List<string> Changed(string settingsId, Dictionary<string, string> values) =>
        values.Where(v => _overrides.Get(settingsId, v.Key) != v.Value).Select(v => $"{settingsId}.{v.Key}").ToList();

    private string WhenApplied => _client is null ? "server not running" : "server running";

    private void StoreOverrides(LiveObjectVm obj, Dictionary<string, string> values)
    {
        var changed = Changed(obj.SettingsId, values);
        _overrides.Set(obj.SettingsId, values);
        try { SettingsOverridesStore.Save(_profileName, _overrides); }
        catch (Exception ex) { ApplyReport = Loc.T("Override not saved: ") + ex.Message; return; }
        ProfileChangeLog.SettingsChanged(_profileName, "mod settings", changed, WhenApplied);
        foreach (var p in obj.AllProperties)
            if (values.TryGetValue(p.Id, out var v)) p.OverrideValue = v;
        obj.RefreshOverrideCount();
        ClearOverridesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Revert()
    {
        if (SelectedObject is null) return;
        foreach (var p in SelectedObject.AllProperties) p.Revert();
        ApplyReport = "";
    }

    /// <summary>Forgets the stored overrides for the selected object. Live: the server keeps its current values; they are just no longer re-applied at launch.</summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void ClearOverrides()
    {
        var obj = SelectedObject;
        if (obj is null) return;
        var cleared = _overrides.Objects.TryGetValue(obj.SettingsId, out var stored) ? stored.Keys.Select(k => $"{obj.SettingsId}.{k}").ToList() : [];
        _overrides.Clear(obj.SettingsId);
        try { SettingsOverridesStore.Save(_profileName, _overrides); }
        catch (Exception ex) { ApplyReport = Loc.T("Overrides not cleared: ") + ex.Message; return; }
        ProfileChangeLog.SettingsChanged(_profileName, "clear mod settings", cleared, WhenApplied);
        foreach (var p in obj.AllProperties)
        {
            p.OverrideValue = null;
            if (!IsLive) p.Value = p.Original;
        }
        obj.RefreshOverrideCount();
        ApplyReport = IsLive
            ? Loc.T("Overrides cleared for this object; the server keeps its current values, they are just not re-applied at the next launch.")
            : Loc.T("Overrides cleared for this object; values shown are the last ones the server reported.");
        Log?.Invoke($"mod settings: overrides cleared for {obj.SettingsId}");
        if (!IsLive) UpdateOfflineState();
        ClearOverridesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Reload()
    {
        if (_client is not null)
        {
            var doc = _client.Read();
            if (doc is not null) OnDocument(doc);
            return;
        }
        OnProfileSelected(_profileName);
    }
}
