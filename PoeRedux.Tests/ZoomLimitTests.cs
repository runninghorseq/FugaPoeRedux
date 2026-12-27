using PoeRedux.Models;
using PoeRedux.Patches;
using PoeRedux.Services;
using PoeRedux.ViewModels;
using System.Text.Json.Nodes;
using Xunit;

namespace PoeRedux.Tests;

/// <summary>The warning above the highest zoom at which the ground is complete, with the ZL rules of the spec.</summary>
public class ZoomLimitTests
{
    private const string Warning = "At this zoom, parts of the ground may be missing.";

    private static Camera CameraOf(PoeGame game) => PatchCatalog.Create(game).OfType<Camera>().Single();

    [Theory]
    [InlineData(1.2, false)]
    [InlineData(3.4, false)]
    [InlineData(3.5, false)] // the limit itself was seen to be complete
    [InlineData(3.6, true)]
    [InlineData(10, true)]
    public void Only_a_zoom_above_the_limit_warns(double zoom, bool warns) // ZL-2
    {
        var panel = new CameraViewModel(new Camera { WholeGroundZoom = 3.5 }) { Zoom = zoom };
        Assert.Equal(warns ? Warning : null, panel.GroundNote);
    }

    [Fact]
    public void Without_a_measured_limit_nothing_warns() // ZL-1
    {
        var panel = new CameraViewModel(new Camera()) { Zoom = Camera.MaxZoom };
        Assert.Null(panel.GroundNote);
    }

    [Fact]
    public void The_view_hears_of_the_warning() // ZL-2
    {
        var panel = new CameraViewModel(new Camera { WholeGroundZoom = 3 });
        var changes = 0;
        panel.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(CameraViewModel.GroundNote) ? 1 : 0;
        panel.Zoom = 3.1;
        panel.Zoom = 3;
        Assert.Equal(2, changes);
    }

    [Fact]
    public void The_whole_range_can_still_be_chosen() // ZL-3
    {
        var camera = new Camera { WholeGroundZoom = 3 };
        var panel = new CameraViewModel(camera) { Zoom = 10 };
        Assert.Equal((10, 10, 10.0), (panel.Max, panel.Zoom, camera.ZoomLevel));
    }

    [Theory]
    [InlineData(PoeGame.PoE1)]
    [InlineData(PoeGame.PoE2)]
    public void Every_quick_zoom_and_the_default_are_within_the_limit(PoeGame game) // ZL-4
    {
        // No number yet is no limit. This fails when one is measured below a quick zoom.
        var limit = CameraOf(game).WholeGroundZoom ?? Camera.MaxZoom;
        Assert.All(CameraViewModel.QuickZooms.Append(Camera.DefaultZoom), zoom => Assert.InRange(zoom, Camera.MinZoom, limit));
    }

    [Fact]
    public void A_saved_zoom_above_the_limit_stays() // ZL-5
    {
        var camera = new Camera { WholeGroundZoom = 3 };
        camera.LoadSettings(new JsonObject { ["zoom"] = 6.5 });
        var panel = new CameraViewModel(camera);
        panel.Reload();
        Assert.Equal((6.5, Warning), (panel.Zoom, panel.GroundNote));
        Assert.Equal(6.5, (double)camera.SaveSettings()!["zoom"]!);
    }
}
