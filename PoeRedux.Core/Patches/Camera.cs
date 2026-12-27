using LibBundle3.Nodes;
using PoeRedux.Helpers;
using PoeRedux.Models;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace PoeRedux.Patches;

public class Camera : IPatch, IPatchSettings
{
    public const double MinZoom = 1.2;
    public const double MaxZoom = 10;
    public const double DefaultZoom = 2.4;

    // The highest zoom at which no ground is missing, measured in the game (ZL-1). Null: nobody has measured it yet, and
    // then nothing warns. Write the date and the places beside a number. #73 is from PoE 2 and does not give its zoom.
    private static readonly double? WholeGroundInPoE1 = null;
    private static readonly double? WholeGroundInPoE2 = null;

    /// <param name="game">The game whose limit applies, or null for none.</param>
    public Camera(PoeGame? game = null) => WholeGroundZoom = game switch
    {
        PoeGame.PoE1 => WholeGroundInPoE1,
        PoeGame.PoE2 => WholeGroundInPoE2,
        _ => null,
    };

    /// <summary>Above this zoom, parts of the ground may be missing. Null when it is not known. It limits nothing (ZL-3).</summary>
    public double? WholeGroundZoom { get; set; }

    /// <summary>Whether the chosen zoom is above <see cref="WholeGroundZoom"/>.</summary>
    public bool MayMissGround => ZoomLevel > WholeGroundZoom;

    public string Id => "camera";
    public string Name => "Camera";
    public string Description => "Default zoom level";

    private double _zoomLevel = DefaultZoom;

    /// <summary>Default zoom, kept between <see cref="MinZoom"/> and <see cref="MaxZoom"/> and rounded to 0.1.</summary>
    public double ZoomLevel
    {
        get => _zoomLevel;
        set => _zoomLevel = Math.Round(Math.Clamp(value, MinZoom, MaxZoom), 1);
    }

    // Calls that move or zoom the camera. They are removed from every .ot and .otc file except character.ot.
    private static readonly string[] CameraFunctions =
    [
        "CreateCameraZoomNode",
        "ClearCameraZoomNode",
        "ClearCameraZoomNodes",
        "CreateCameraLookAtNode",
        "ClearCameraLookAtNodes",
        "CreateCameraPanNode",
        "ClearCameraPanNode",
        "ClearCameraPanNodes",
        // "CreateCameraRotationNode",
        // "ClearCameraRotationNode",
        // "EnableBoneFollowingCamera",
        // "DisableBoneFollowingCamera",
        "SetCustomCameraSpeed",
        "RemoveCustomCameraSpeed",
        "FaceCamera",
    ];

    public void Collect(DirectoryNode root, PatchPlan plan)
    {
        var character = GameTree.FindFile(root, "metadata/characters/character.ot");
        if (character is not null)
        {
            string zoomLevel = ZoomLevel.ToString("0.0", CultureInfo.InvariantCulture);
            plan.Add(character, bytes => PatchCharacterFile(bytes, zoomLevel));
        }

        var removeCalls = Utf16.Edit(text => CameraFunctions.Any(f => text.Contains(f)) ? RemoveCameraFunctions(text) : null);
        foreach (var file in GameTree.FindFiles(GameTree.FindDirectory(root, "metadata"), ".ot", ".otc"))
        {
            if (file.Name != "character.ot")
                plan.Add(file, removeCalls);
        }
    }

    public JsonObject? SaveSettings() =>
        ZoomLevel == DefaultZoom ? null : new JsonObject { ["zoom"] = ZoomLevel };

    public void LoadSettings(JsonObject settings, Action<string>? ignored = null)
    {
        ResetSettings();
        if (SavedValue.Read<double>(settings["zoom"], "zoom", ignored, out var zoom, double.IsFinite))
            ZoomLevel = zoom;
    }

    public void ResetSettings() => ZoomLevel = DefaultZoom;

    // Sets the default zoom: replaces the line with CreateCameraZoomNode, or adds one after "team = 1".
    private static byte[] PatchCharacterFile(byte[] bytes, string zoomLevel)
    {
        string data = Encoding.Unicode.GetString(bytes);
        List<string> lines = data.Split("\r\n").ToList();
        string zoomLine = $"\ton_initial_position_set = {{CreateCameraZoomNode(5000.0, 5000.0, {zoomLevel});}} ";

        if (data.Contains("CreateCameraZoomNode"))
        {
            int x = lines.FindIndex(line => line.Contains("CreateCameraZoomNode"));
            lines[x] = zoomLine;
        }
        else
        {
            int index = lines.FindIndex(x => x.Contains("team = 1"));
            if (index != -1)
                lines.Insert(index + 1, zoomLine);
        }
        return Encoding.Unicode.GetBytes(string.Join("\r\n", lines));
    }

    private static string RemoveCameraFunctions(string data)
    {
        foreach (var func in CameraFunctions)
        {
            int pos = 0;
            while ((pos = data.IndexOf(func, pos, StringComparison.Ordinal)) != -1)
            {
                // Check if this is actually a function call (optionally preceded by identifier.)
                int start = pos;

                // Look backwards for optional prefix (like "camera_controller.")
                while (start > 0 && (char.IsLetterOrDigit(data[start - 1]) || data[start - 1] == '_' || data[start - 1] == '.'))
                {
                    start--;
                }

                // Skip whitespace after function name
                int parenPos = pos + func.Length;
                while (parenPos < data.Length && char.IsWhiteSpace(data[parenPos]))
                {
                    parenPos++;
                }

                // Check if followed by opening parenthesis
                if (parenPos >= data.Length || data[parenPos] != '(')
                {
                    pos++;
                    continue;
                }

                // Find matching closing parenthesis
                int depth = 1;
                int endPos = parenPos + 1;
                while (endPos < data.Length && depth > 0)
                {
                    if (data[endPos] == '(') depth++;
                    else if (data[endPos] == ')') depth--;
                    endPos++;
                }

                if (depth != 0)
                {
                    pos++;
                    continue; // Unmatched parentheses
                }

                // Skip whitespace and check for semicolon
                while (endPos < data.Length && char.IsWhiteSpace(data[endPos]))
                {
                    endPos++;
                }

                if (endPos < data.Length && data[endPos] == ';')
                {
                    endPos++; // Include the semicolon
                    data = data.Remove(start, endPos - start); // Remove the entire function call
                    pos = start; // Continue from where we removed
                }
                else
                {
                    pos++;
                }
            }
        }
        return data;
    }
}
