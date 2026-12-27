#:property PublishAot=false

// Texts for a Vietnamese speaker to read: dotnet run scripts/vietnamese.cs -- <commit of the last reading>
// Writes artifacts/vietnamese.html with the texts that are new or changed since that commit, and then those that a player
// rarely sees, such as errors. With --new after the commit only the first ones. The numbers are for the answer.

using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

// Headings in Vietnamese.cs whose texts need a fault, a game update or a rare choice to show.
string[] rare =
[
    "A copy of the backup (backup-to-go)", "The state of the backup", "After Apply", "Before Apply", "After Restore",
    "Files that the game replaced", "The backup: check and delete", "Errors", "The search for the patch that breaks the game",
    "The game's own error", "A new version", "Removing PoeRedux", "The report", "A run that did not finish", "The size of the backup",
    "A patch that found nothing, and a new version", "The window with the logs", "Check for a new version, from the menu",
];

if (args.Length is 0 or > 2 || args[0].StartsWith('-') || (args.Length == 2 && args[1] != "--new"))
    return Fail("Usage: dotnet run scripts/vietnamese.cs -- <commit of the last reading> [--new]");

const string file = "PoeRedux.Core/Services/Vietnamese.cs";
var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, ".."));
if (Before(args[0]) is not { } old)
    return Fail($"Git has no {file} at {args[0]}.");
var now = Read(File.ReadAllText(Path.Combine(root, file)));
if (now.Count == 0 || old.Count == 0)
    return Fail($"No texts found in {file}. Did its layout change?");
if (rare.Except(now.Select(t => t.Heading)).ToList() is { Count: > 0 } gone)
    return Fail($"{file} has no heading: " + string.Join(", ", gone));

var known = old.Select(t => (t.English, t.Vietnamese)).ToHashSet();
var fresh = now.Where(t => !known.Contains((t.English, t.Vietnamese))).ToList();
var seldom = args.Length == 2 ? [] : now.Except(fresh).Where(t => rare.Contains(t.Heading)).ToList();

var number = 0;
var page = new StringBuilder("""
    <!DOCTYPE html><html lang="vi"><meta charset="utf-8"><title>PoeRedux: Vietnamese texts</title>
    <style>body{font:16px/1.5 "Segoe UI",system-ui,sans-serif;max-width:1100px;margin:2em auto;padding:0 1em}
    table{border-collapse:collapse;width:100%}td{border-top:1px solid #ccc;padding:.4em .6em;vertical-align:top}
    td:first-child{color:#777;text-align:right;width:2.5em}td:last-child{color:#666;width:45%}</style>
    <h1>PoeRedux: Vietnamese texts</h1>
    <p>Write down the number of each text that reads badly, and what it should say. {0} and {1} stand for a name or a number.</p>

    """);
Add($"New or changed since {args[0]}", fresh);
Add("Rarely seen in the window", seldom);
var target = Path.Combine(root, "artifacts", "vietnamese.html");
Directory.CreateDirectory(Path.GetDirectoryName(target)!);
File.WriteAllText(target, page.ToString());
Console.WriteLine($"{fresh.Count} new or changed, {seldom.Count} rarely seen: {target}");
return 0;

void Add(string title, List<Entry> texts)
{
    page.Append($"<h2>{WebUtility.HtmlEncode(title)}: {texts.Count}</h2>\n");
    foreach (var group in texts.GroupBy(t => t.Heading))
    {
        page.Append($"<h3>{WebUtility.HtmlEncode(group.Key)}</h3>\n<table>\n");
        foreach (var text in group)
            page.Append($"<tr><td>{++number}<td>{WebUtility.HtmlEncode(text.Vietnamese)}<td lang=\"en\">{WebUtility.HtmlEncode(text.English)}\n");
        page.Append("</table>\n");
    }
}

// The entries of the dictionary, in order, each with the comment above its group.
static List<Entry> Read(string code)
{
    var entries = new List<Entry>();
    var heading = "";
    foreach (Match m in Regex.Matches(code, """^\s*// (?<h>.+?)\r?$|\["(?<e>(?:[^"\\]|\\.)*)"\]\s*=\s*"(?<v>(?:[^"\\]|\\.)*)",""", RegexOptions.Multiline))
    {
        if (m.Groups["h"].Success)
            heading = m.Groups["h"].Value;
        else
            entries.Add(new(heading, Regex.Unescape(m.Groups["e"].Value), Regex.Unescape(m.Groups["v"].Value)));
    }
    return entries;
}

List<Entry>? Before(string commit)
{
    var start = new ProcessStartInfo("git", ["show", $"{commit}:{file}"])
    {
        WorkingDirectory = root, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
    };
    using var git = Process.Start(start)!;
    var code = git.StandardOutput.ReadToEnd();
    git.WaitForExit();
    return git.ExitCode == 0 ? Read(code) : null;
}

static int Fail(string why)
{
    Console.Error.WriteLine(why);
    return 1;
}

static string SourcePath([CallerFilePath] string path = "") => path;

record Entry(string Heading, string English, string Vietnamese);
