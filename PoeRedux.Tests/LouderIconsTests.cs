using PoeRedux.Models;
using PoeRedux.Patches;
using PoeRedux.Services;
using PoeRedux.ViewModels;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static PoeRedux.Tests.MissingUniquesTests;

namespace PoeRedux.Tests;

/// <summary>Another icon for strongboxes, which the game marks itself. The LI rules are in docs/product/parts.</summary>
public sealed class LouderIconsTests
{
    private const string Kind = "marked_strongboxes", Folder = "metadata/chests/strongboxes/";
    private const string Base = Folder + "strongbox.ot", Child = Folder + "unique/child.ot", Own = Folder + "arcanist.ot";
    private const string Scripted = Folder + "scripted.ot", Other = "metadata/chests/barrel.ot";

    private static string Box(string icon) =>
        $"version 2\r\nextends \"Metadata/Chests/Chest\"\r\n\r\nMinimapIcon\r\n{{\r\n\t// icon = \"Old\"\r\n\ticon = \"{icon}\"\r\n\topened_icon = \"Opened\"\r\n\tview_distance = \"150\"\r\n}}\r\n\r\nChest\r\n{{\r\n\ticon = \"NotOnTheMap\"\r\n\ton_open = {{ HideMinimapIcon(); }}\r\n}}\r\n";

    private const string ChildText = "version 2\r\nextends \"Metadata/Chests/StrongBoxes/Strongbox\"\r\n\r\nChest\r\n{\r\n}\r\n";
    private static readonly string ScriptedText = Box("Strongbox").Replace("HideMinimapIcon()", "SetMinimapIcon( Opened )", StringComparison.Ordinal);

    private static byte[] Utf16(string text) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];

    private static TestGame Game() => new(new Dictionary<string, byte[]>
    {
        [Base] = Utf16(Box("Strongbox")),
        [Own] = Utf16(Box("StrongboxArcanist")),
        [Child] = Utf16(ChildText),
        [Scripted] = Utf16(ScriptedText),
        [Other] = Utf16(Box("Strongbox")),
        ["data/stats.datc64"] = Table(8, [new Row().String(0, "monster_minimap_icon")]),
        ["data/minimapicons.datc64"] = Table(8, ((string[])["Strongbox", "StrongboxArcanist", "StarRed"]).Select(i => new Row().String(0, i))),
    });

    /// <summary>The patch with every switch off, so that only the kinds of the game change files.</summary>
    private static MonsterIcons Patch(string? icon)
    {
        var patch = new MonsterIcons(PoeGame.PoE1);
        patch.Off.UnionWith(patch.Switches.Select(s => s.Id));
        patch.SetMarkedIcon(Kind, icon);
        return patch;
    }

    private static string Read(TestGame game, string path) => Encoding.Unicode.GetString(game.Read(path)!).TrimStart('\uFEFF');

    [Fact]
    public void Only_the_name_of_the_icon_changes() // LI-3, LI-5
    {
        using var game = Game();
        var patch = Patch("StarRed");

        game.Apply(patch);

        // The comment, the icon of the other state and the other lines are as before, and the one that inherits
        // needs no change: it has the icon of its base.
        Assert.Equal(Box("StarRed"), Read(game, Base));
        Assert.Equal(Box("StarRed"), Read(game, Own));
        Assert.Equal(ChildText, Read(game, Child));
        Assert.Equal(Box("Strongbox"), Read(game, Other));
        Assert.Contains(patch.Notes, n => n.Contains("StarRed in 2 of 4 files, in place of Strongbox, StrongboxArcanist", StringComparison.Ordinal));
        Assert.Contains(patch.Notes, n => n.Contains("child.ot (extends metadata/chests/strongboxes/strongbox)", StringComparison.Ordinal));
        Assert.Empty(patch.Parts.Missing);
    }

    [Fact]
    public void An_icon_that_a_script_sets_stays() // LI-4
    {
        using var game = Game();
        var patch = Patch("StarRed");

        game.Apply(patch);

        Assert.Equal(ScriptedText, Read(game, Scripted));
        Assert.Contains(patch.Notes, n => n.Contains("set by a script", StringComparison.Ordinal) && n.Contains(Scripted, StringComparison.Ordinal));
    }

    [Fact]
    public void The_icon_of_the_game_changes_no_file() // LI-2
    {
        using var game = Game();
        var patch = Patch(null);
        Assert.True(patch.NothingChosen);

        game.Apply(patch);

        Assert.Equal(Box("Strongbox"), Read(game, Base));
        Assert.All(Enum.GetValues<PoeGame>(), g => Assert.Null(new MonsterIcons(g).MarkedIconOf(Kind)));
    }

    [Fact]
    public void Another_choice_starts_from_the_original_and_Restore_brings_it_back() // LI-2, LI-3
    {
        using var game = Game();
        game.Apply(Patch("StarRed"));
        var first = game.Read(Base);
        game.Apply(Patch("StarRed"));
        Assert.Equal(first, game.Read(Base));

        game.Apply(Patch("StrongboxArcanist"));
        Assert.Equal(Box("StrongboxArcanist"), Read(game, Base));

        game.Restore();
        Assert.Equal(Utf16(Box("Strongbox")), game.Read(Base));
    }

    [Fact]
    public void An_icon_that_is_gone_leaves_the_icon_of_the_game() // LI-2
    {
        using var game = Game();
        var patch = Patch("GoneIcon");
        var panel = new MonsterIconsViewModel(patch, new IconCatalog(PoeGame.PoE1));

        PartReport.Show([patch], game.Apply(patch));

        Assert.Equal(Box("Strongbox"), Read(game, Base));
        Assert.Equal("The icon you chose is no longer in the game. The game's own icon is used.", panel.Marked.Single().Note);
    }

    [Fact]
    public void A_game_without_these_objects_says_that_nothing_was_found()
    {
        using var game = new TestGame(new Dictionary<string, byte[]>
        {
            [Child] = Utf16(ChildText),
            ["data/stats.datc64"] = Table(8, [new Row().String(0, "monster_minimap_icon")]),
            ["data/minimapicons.datc64"] = Table(8, [new Row().String(0, "StarRed")]),
        });
        var patch = Patch("StarRed");

        PartReport.Show([patch], game.Apply(patch));

        Assert.Equal(["Strongboxes"], patch.Parts.Missing);
    }

    [Theory]
    [InlineData("MinimapIcon { icon = \"A\" }", "MinimapIcon { icon = \"New\" }")]
    [InlineData("MinimapIcon\r\n{\r\n\ticon=\"\"\r\n}", "MinimapIcon\r\n{\r\n\ticon=\"New\"\r\n}")]
    [InlineData("MinimapIcon { icon = \"New\" }", null)]
    [InlineData("MinimapIcon { small_icon = \"A\" }", null)]
    [InlineData("MinimapIcon { // icon = \"A\"\r\n}", null)]
    [InlineData("client { MinimapIcon { icon = \"A\" } }", null)]
    [InlineData("Chest { icon = \"A\" }", null)]
    [InlineData("MinimapIcon { icon = \"A\"", null)]
    public void Only_the_block_of_the_map_is_read(string text, string? expected) => // LI-3
        Assert.Equal(expected, MonsterIcons.ReplaceIcon(text, "New"));

    [Fact]
    public void The_panel_starts_with_the_icon_of_the_game_and_can_go_back_to_it() // LI-1, LI-2
    {
        var patch = new MonsterIcons(PoeGame.PoE2);
        var panel = new MonsterIconsViewModel(patch, new IconCatalog(PoeGame.PoE2));
        var (section, row) = (panel.Sections[^1], panel.Marked.Single());
        var summary = panel.Summary;
        Assert.Equal(("ALREADY ON THE MAP", "0/1", "Strongboxes"), (section.Title, section.Count, row.Name));
        Assert.Equal(("Game's icon", true, false, false), (row.Icon.ShownName, row.Icon.ShowsName, row.Icon.CanFollow, row.HasSwitch));
        Assert.Null(patch.SaveSettings());

        row.Icon.PickCommand.Execute(new IconViewModel("StarRed", null, false));
        Assert.Equal(("StarRed", "StarRed", true, "1/1"), (patch.MarkedIconOf(Kind), row.Icon.ShownName, row.Icon.CanFollow, section.Count));
        Assert.NotEqual(summary, panel.Summary);

        Assert.Equal("Use the game's icon", row.Icon.FollowText);
        row.Icon.FollowCommand.Execute(null);
        Assert.Equal((null, "Game's icon", summary), (patch.MarkedIconOf(Kind), row.Icon.ShownName, panel.Summary));
    }

    [Fact]
    public void The_choice_is_saved_and_a_name_that_is_no_icon_is_ignored() // LI-2
    {
        var patch = Patch("StarRed");
        var again = new MonsterIcons(PoeGame.PoE1);
        again.LoadSettings(patch.SaveSettings()!);
        Assert.Equal(("StarRed", false), (again.MarkedIconOf(Kind), again.NothingChosen));

        again.LoadSettings(new JsonObject { ["marked_strongboxesIcon"] = "a\" } Bad {" });
        Assert.Null(again.MarkedIconOf(Kind));
    }
}
