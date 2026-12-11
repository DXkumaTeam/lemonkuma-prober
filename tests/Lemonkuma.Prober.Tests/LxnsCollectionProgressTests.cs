using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Lxns.Enums;
using Lemonkuma.Prober.Lxns.Models;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class LxnsCollectionProgressTests
{
    private const string PlateJson = """{"success":true,"code":200,"data":{"id":7,"name":"p","genre":"g"}}""";
    private const string IconJson = """{"success":true,"code":200,"data":{"id":8,"name":"i","genre":"g"}}""";
    private const string FrameJson = """{"success":true,"code":200,"data":{"id":9,"name":"f","genre":"g"}}""";
    private const string TrophyJson =
        """{"success":true,"code":200,"data":{"id":10,"name":"t","genre":"g","color":"Gold","release_date":"2024-03-01"}}""";

    [Theory]
    [InlineData(CollectionType.Plate, PlateJson, 7, "/api/v0/maimai/player/123/plate/7")]
    [InlineData(CollectionType.Icon, IconJson, 8, "/api/v0/maimai/player/123/icon/8")]
    [InlineData(CollectionType.Frame, FrameJson, 9, "/api/v0/maimai/player/123/frame/9")]
    [InlineData(CollectionType.Trophy, TrophyJson, 10, "/api/v0/maimai/player/123/trophy/10")]
    public async Task EveryCollectionTypeUsesItsOwnWireName(CollectionType type, string json, int id,
        string expectedPath)
    {
        RecordingHandler handler = new();
        handler.Respond(json: json);
        LxnsDeveloperClient client = new("token", handler);

        Collection progress = type switch
        {
            CollectionType.Plate => await client.GetNamePlateProgressAsync(123, id),
            CollectionType.Icon => await client.GetIconProgressAsync(123, id),
            CollectionType.Frame => await client.GetFrameProgressAsync(123, id),
            _ => await client.GetTrophyProgressAsync(123, id),
        };

        Assert.Equal(expectedPath, Assert.Single(handler.Requests).Path);
        Assert.False(string.IsNullOrEmpty(progress.Name));
    }

    [Fact]
    public async Task TrophyCarriesTheDocumentedTitleFieldsAndDerivedUrl()
    {
        RecordingHandler handler = new();
        handler.Respond(json: TrophyJson);

        Trophy trophy = await new LxnsDeveloperClient("token", handler).GetTrophyProgressAsync(42, 10);

        Assert.Equal(TitleColor.Gold, trophy.Color);
        Assert.Equal("2024-03-01", trophy.ReleaseDate);
        Assert.Equal("https://assets2.lxns.net/maimai/trophy/10.png", trophy.Url);
    }

    [Theory]
    [InlineData("Gold")]
    [InlineData("gold")]
    [InlineData("GOLD")]
    public async Task TrophyColorParsesInAnyCase(string color)
    {
        RecordingHandler handler = new();
        handler.Respond(json:
            $$$"""{"success":true,"code":200,"data":{"id":10,"name":"t","genre":"g","color":"{{{color}}}"}}""");

        Trophy trophy = await new LxnsDeveloperClient("token", handler).GetTrophyProgressAsync(42, 10);

        Assert.Equal(TitleColor.Gold, trophy.Color);
    }

    [Fact]
    public async Task PlateConvenienceStillWorks()
    {
        RecordingHandler handler = new();
        handler.Respond(json: PlateJson);

        NamePlate plate = await new LxnsDeveloperClient("token", handler).GetNamePlateProgressAsync(42, 7);

        Assert.Equal(7, plate.Id);
        Assert.Equal("/api/v0/maimai/player/42/plate/7", Assert.Single(handler.Requests).Path);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    public async Task UnknownCollectionTypesNeverHitTheWire(int raw)
    {
        RecordingHandler handler = new();
        LxnsDeveloperClient client = new("token", handler);

        ArgumentOutOfRangeException exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => client.GetCollectionProgressAsync<Collection>(1, (CollectionType)raw, 7));

        Assert.Empty(handler.Requests);
        Assert.Equal((CollectionType)raw, exception.ActualValue);
    }

    [Fact]
    public async Task PlayerWrappersCoverEveryType()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"success":true,"code":200,"data":{"name":"p","rating":1,"friend_code":55,"course_rank":0,"class_rank":0,"star":0}}""");
        handler.Respond(json: IconJson);
        handler.Respond(json: FrameJson);
        handler.Respond(json: TrophyJson);
        LxnsDeveloperClient client = new("token", handler);
        Player player = await client.GetPlayerAsync(55);

        await player.GetIconProgressAsync(8);
        await player.GetFrameProgressAsync(9);
        await player.GetTrophyProgressAsync(10);

        Assert.Equal(
            ["/api/v0/maimai/player/55/icon/8", "/api/v0/maimai/player/55/frame/9",
             "/api/v0/maimai/player/55/trophy/10"],
            handler.Requests.Skip(1).Select(x => x.Path));
    }
}
