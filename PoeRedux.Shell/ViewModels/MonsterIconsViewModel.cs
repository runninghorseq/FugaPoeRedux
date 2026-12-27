using CommunityToolkit.Mvvm.ComponentModel;
using PoeRedux.Patches;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.ViewModels;

/// <summary>A heading of Monster Icons and the switches under it.</summary>
public sealed partial class IconSectionViewModel(string title, IReadOnlyList<IIconRow> switches) : ObservableObject
{
    public string Title => Known(title).Edit(text => text.ToUpperInvariant());
    public IReadOnlyList<IIconRow> Switches { get; } = switches;

    /// <summary>How many of the heading's switches are on.</summary>
    public string Count => $"{Switches.Count(s => s.IsOn)}/{Switches.Count}";

    public void Refresh() => OnPropertyChanged(nameof(Count));
    public void Retranslate() => OnPropertyChanged("");
}

/// <summary>A kind of object that the game marks itself: it has no switch, only the game's icon or one of the player (LI-2).</summary>
public sealed class MarkedIconViewModel : ObservableObject, IIconRow
{
    private readonly MonsterIcons _patch;
    private readonly MonsterIcons.MarkedKind _kind;

    public MarkedIconViewModel(MonsterIcons.MarkedKind kind, MonsterIcons patch, IconCatalog icons, Action changed)
    {
        (_kind, _patch) = (kind, patch);
        Icon = new IconPickerViewModel(icons, T($"Icon for {Known(kind.Name).Edit(name => name.ToLowerInvariant())}"),
            () => patch.MarkedIconOf(kind.Id) ?? "", icon => Set(icon),
            isOwn: () => IsOn, follow: () => Set(null), none: T("Game's icon"), followText: T("Use the game's icon"));

        void Set(string? icon)
        {
            patch.SetMarkedIcon(kind.Id, icon);
            OnPropertyChanged(nameof(IsOn));
            OnPropertyChanged(nameof(Note));
            changed();
        }
    }

    public string Id => _kind.Id;
    public string Name => Known(_kind.Name);
    public IconPickerViewModel Icon { get; }
    IconPickerViewModel? IIconRow.Icon => Icon;
    public bool HasSwitch => false;

    /// <summary>Whether the player chose an icon. Only the picker changes it.</summary>
    public bool IsOn { get => _patch.MarkedIconOf(Id) is not null; set { } }

    public string? Note => IsOn ? _patch.Parts.NoteOf(Id) : null;

    public void Retranslate()
    {
        OnPropertyChanged("");
        Icon.Retranslate();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Note));
        Icon.Refresh();
    }
}

public sealed class MonsterIconsViewModel : SettingsViewModel
{
    private readonly IconCatalog _icons;

    public MonsterIconsViewModel(MonsterIcons patch, IconCatalog icons) : base(patch)
    {
        _icons = icons;
        _icons.Changed += RefreshIcons;
        Switches = patch.Switches.Select(s => new SwitchItemViewModel(s, patch, SwitchChanged)
        {
            Icon = patch.IconOf(s.Id) is null ? null : new IconPickerViewModel(icons, T($"Icon for {Known(s.Name).Edit(name => name.ToLowerInvariant())}"),
                () => patch.IconOf(s.Id) ?? "", icon => { patch.SetIcon(s.Id, icon); NotifyChanged(); }),
        }).ToList();
        Marked = MonsterIcons.MarkedKinds.Select(k => new MarkedIconViewModel(k, patch, icons, SwitchChanged)).ToList();
        Sections = Switches
            .GroupBy(s => patch.SectionOf(s.Id))
            .OrderBy(g => g.Key == MonsterIcons.BeastsSection)
            .Select(g => new IconSectionViewModel(g.Key, g.ToList<IIconRow>()))
            .Append(new IconSectionViewModel(MonsterIcons.MarkedSection, Marked))
            .ToList();
    }

    public IReadOnlyList<SwitchItemViewModel> Switches { get; }

    /// <summary>What the game marks itself, each with the game's icon or one of the player.</summary>
    public IReadOnlyList<MarkedIconViewModel> Marked { get; }

    /// <summary>The switches under their headings: monsters first and open, then each kind of object.</summary>
    public IReadOnlyList<IconSectionViewModel> Sections { get; }

    private void SwitchChanged()
    {
        foreach (var section in Sections)
            section.Refresh();
        NotifyChanged();
    }

    // Another icon for what the game marks counts once it is chosen: left alone, it is nothing that is off.
    public override string Summary => T($"{Switches.Count(s => s.IsOn) + Marked.Count(m => m.IsOn)} of {Switches.Count + Marked.Count(m => m.IsOn)}");

    public override void Retranslate()
    {
        base.Retranslate();
        foreach (var item in Switches)
            item.Retranslate();
        foreach (var item in Marked)
            item.Retranslate();
        foreach (var section in Sections)
            section.Retranslate();
    }

    public override bool ReadsList => true;
    public override Task Reading => _icons.Reading;
    public override Task LoadAsync(string? path) => _icons.LoadAsync(path);
    public override Task LookAgain(string path) => _icons.LookAgain(path);

    public override void ShowParts() => Reload();

    private void RefreshIcons()
    {
        foreach (var item in Switches)
            item.Icon?.Refresh();
        foreach (var item in Marked)
            item.Icon.Refresh();
    }

    public override void Reload()
    {
        foreach (var item in Switches)
            item.Refresh();
        foreach (var item in Marked)
            item.Refresh();
        foreach (var section in Sections)
            section.Refresh();
    }
}
