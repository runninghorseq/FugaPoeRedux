using LibBundle3.Nodes;
using LibBundle3.Records;
using PoeRedux.Helpers;
using System.Text.RegularExpressions;
using static PoeRedux.Services.Phrase;

namespace PoeRedux.Patches;

/// <summary>
/// Other icons for objects that the game itself marks (louder-icons). Only the name of the icon in the object's
/// MinimapIcon block changes, so when it shows and when it goes away stays the game's work (LI-3). No block is added:
/// that would change the order of the components (see <see cref="OtFile"/>).
/// </summary>
public sealed partial class MonsterIcons
{
    /// <param name="Id">The key in the saved settings, and the part in the report of a run.</param>
    /// <param name="Folder">Every object type in it and below it belongs to the kind.</param>
    public sealed record MarkedKind(string Id, string Name, string Folder);

    public const string MarkedSection = "Already on the map";

    /// <summary>
    /// What the game marks and the player can give another icon (LI-1). In PoE 2, 24 of 29 strongboxes had an icon on
    /// 23 Dec 2026. PoE 1 was not counted, and nobody has seen a changed icon in either game yet.
    /// </summary>
    public static IReadOnlyList<MarkedKind> MarkedKinds { get; } =
        [new("marked_strongboxes", "Strongboxes", "metadata/chests/strongboxes")];

    // Only the kinds with an icon of the player; the others keep the game's (LI-2).
    private readonly Dictionary<string, string> _marked = new(StringComparer.Ordinal);

    /// <summary>The icon the player chose for a kind, or null for the game's own.</summary>
    public string? MarkedIconOf(string kindId) => _marked.GetValueOrDefault(kindId);

    /// <param name="icon">An Id of the MinimapIcons table, or null for the game's own icon.</param>
    public void SetMarkedIcon(string kindId, string? icon)
    {
        if (icon is null)
            _marked.Remove(kindId);
        else if (IsIconName(icon) && MarkedKinds.Any(k => k.Id == kindId))
            _marked[kindId] = icon;
    }

    private IEnumerable<MarkedKind> ChosenKinds => MarkedKinds.Where(k => _marked.ContainsKey(k.Id));

    public override bool NothingChosen => base.NothingChosen && _marked.Count == 0;

    private void CollectMarked(DirectoryNode root, PatchPlan plan, IReadOnlyDictionary<string, int> iconRows)
    {
        foreach (var kind in ChosenKinds)
        {
            var icon = _marked[kind.Id];
            if (!iconRows.ContainsKey(icon))
            {
                // The kind did not find nothing: its objects are as the game made them, and the panel says why.
                _notes.Add($"{kind.Id}: no minimap icon {icon}, the game's icon stays");
                Parts.Found(kind.Id);
                Parts.Detail(kind.Id, T("The icon you chose is no longer in the game. The game's own icon is used."));
                continue;
            }

            // The files are read now and not in the transforms, so that the log can say what they looked like.
            var changed = new List<FileRecord>();
            var names = new SortedSet<string>(StringComparer.Ordinal);
            List<string> scripted = [], without = [];
            var files = GameTree.FindFiles(GameTree.FindDirectory(root, kind.Folder), ".ot");
            foreach (var file in files)
            {
                var text = Utf16.Text(plan.ReadOriginal(file.Record));
                if (SetsIconByScript(text))
                    scripted.Add(file.Record.Path);
                else if (IconNames(text) is { Count: > 0 } found)
                {
                    names.UnionWith(found.Select(m => m.Groups["name"].Value));
                    changed.Add(file.Record);
                }
                else
                    without.Add($"{file.Record.Path} (extends {string.Join(", ", OtFile.Parse(text).Parents)})");
            }

            foreach (var file in changed)
                plan.Add(file, Utf16.Edit(text => ReplaceIcon(text, icon)));
            if (changed.Count > 0)
                Parts.Found(kind.Id);
            _notes.Add($"{kind.Id}: {icon} in {changed.Count} of {files.Count} files, in place of {(names.Count == 0 ? "nothing" : string.Join(", ", names))}");
            AddFiles("the icon is set by a script, left as it is", scripted);
            AddFiles("no icon of its own, it has the one of the type it extends, or none", without);

            void AddFiles(string what, List<string> paths)
            {
                const int most = 10;
                if (paths.Count > 0)
                    _notes.Add($"{kind.Id}: {what}: {string.Join("; ", paths.Take(most))}{(paths.Count > most ? $"; and {paths.Count - most} more" : "")}");
            }
        }
    }

    /// <summary>A script that sets the icon would replace the player's at some moment, so the file is left alone (LI-4).</summary>
    internal static bool SetsIconByScript(string text) => text.Contains("SetMinimapIcon", StringComparison.Ordinal);

    /// <summary>
    /// The file with <paramref name="icon"/> in its MinimapIcon blocks, or null when they name none or that one already.
    /// Other keys of the block, such as the icon of another state, stay (LI-3, LI-5).
    /// </summary>
    internal static string? ReplaceIcon(string text, string icon)
    {
        var result = text;
        // From the end, so that the places of the earlier ones stay right.
        foreach (var name in IconNames(text).Select(m => m.Groups["name"]).Reverse())
            result = string.Concat(result.AsSpan(0, name.Index), icon, result.AsSpan(name.Index + name.Length));
        return result == text ? null : result;
    }

    /// <summary>The lines that name the icon, in the MinimapIcon blocks at the top level of the file.</summary>
    private static List<Match> IconNames(string text) =>
    [
        .. OtFile.TopLevelBlocks(text)
            .Where(b => b.Name == "MinimapIcon")
            .SelectMany(b => IconLine().Matches(text).Where(m => m.Index > b.Open && m.Index < b.Close)),
    ];

    // Not after "//" on its line, and not a longer key that ends in "icon".
    [GeneratedRegex("""(?<=^(?:(?!//)[^\r\n])*)(?<![\w.])icon\s*=\s*"(?<name>[^"\r\n]*)["]""", RegexOptions.Multiline)]
    private static partial Regex IconLine();
}
