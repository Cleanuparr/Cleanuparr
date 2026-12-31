using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class UTorrentResponseParserTests
{
    private readonly UTorrentResponseParser _parser;

    public UTorrentResponseParserTests()
    {
        var logger = Substitute.For<ILogger<UTorrentResponseParser>>();
        _parser = new UTorrentResponseParser(logger);
    }

    #region ParseTorrentList

    [Fact]
    public void ParseTorrentList_FullRow_PopulatesAllFields()
    {
        // Arrange — 27 fields per the spec; using realistic-looking values
        const string json = """
        {
            "build": 45816,
            "torrents": [
                ["HASH123", 137, "Ubuntu.iso", 1024000, 1000, 1024000, 0, 1000, 0, 0, -1, "linux",
                 5, 50, 5, 50, 1, 0, 0, "", "", "", "stream-id", 1700000000, 1700001000, "", "/downloads"]
            ],
            "label": [["linux", 1]]
        }
        """;

        // Act
        var response = _parser.ParseTorrentList(json);

        // Assert
        response.Build.ShouldBe(45816);
        response.Torrents.Count.ShouldBe(1);
        var torrent = response.Torrents[0];
        torrent.Hash.ShouldBe("HASH123");
        torrent.Status.ShouldBe(137);
        torrent.Name.ShouldBe("Ubuntu.iso");
        torrent.Size.ShouldBe(1024000);
        torrent.Progress.ShouldBe(1000);
        torrent.SavePath.ShouldBe("/downloads");
        response.Labels.ShouldContain("linux");
    }

    [Fact]
    public void ParseTorrentList_NumericFieldsAsStrings_StillParsed()
    {
        // Arrange — some µTorrent builds send numeric fields as quoted strings
        const string json = """
        {
            "build": 45816,
            "torrents": [
                ["HASH123", "137", "Ubuntu.iso", "1024000", "1000", "1024000", "0", "1000", "0", "0", "-1", "linux",
                 "5", "50", "5", "50", "1", "0", "0", "", "", "", "stream-id", "1700000000", "1700001000", "", "/downloads"]
            ],
            "label": []
        }
        """;

        // Act
        var response = _parser.ParseTorrentList(json);

        // Assert
        var torrent = response.Torrents.ShouldHaveSingleItem();
        torrent.Status.ShouldBe(137);
        torrent.Size.ShouldBe(1024000);
        torrent.Progress.ShouldBe(1000);
        torrent.ETA.ShouldBe(-1);
        torrent.DateAdded.ShouldBe(1700000000);
    }

    [Fact]
    public void ParseTorrentList_EmptyTorrentsAndLabels_ReturnsEmptyLists()
    {
        // Arrange
        const string json = """{"build": 1, "torrents": [], "label": []}""";

        // Act
        var response = _parser.ParseTorrentList(json);

        // Assert
        response.Torrents.ShouldBeEmpty();
        response.Labels.ShouldBeEmpty();
    }

    [Fact]
    public void ParseTorrentList_MissingTorrents_Throws()
    {
        const string json = """{"build": 1, "label": []}""";

        Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));
    }

    [Fact]
    public void ParseTorrentList_NullTorrents_Throws()
    {
        const string json = """{"build": 1, "torrents": null, "label": []}""";

        Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));
    }

    [Fact]
    public void ParseTorrentList_RowShorterThan27Fields_Throws()
    {
        // Only 5 fields per torrent.
        const string json = """{"build": 1, "torrents": [["HASH", 0, "name", 100, 1000]], "label": []}""";

        // Skipping the row would report zero torrents.
        UTorrentParsingException exception =
            Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));

        exception.Message.ShouldContain("27");
    }

    [Fact]
    public void ParseTorrentList_LabelWithEmptyName_Skipped()
    {
        // Arrange
        const string json = """{"build": 1, "torrents": [], "label": [["", 0], ["good", 1]]}""";

        // Act
        var response = _parser.ParseTorrentList(json);

        // Assert
        response.Labels.ShouldHaveSingleItem().ShouldBe("good");
    }

    [Fact]
    public void ParseTorrentList_MalformedJson_ThrowsUTorrentParsingException()
    {
        // Arrange
        const string json = "{ not valid json";

        // Act / Assert
        Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));
    }

    [Fact]
    public void ParseTorrentList_NullJsonBody_ThrowsUTorrentParsingException()
    {
        // Arrange
        const string json = "null";

        // Act / Assert
        Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));
    }

    [Fact]
    public void ParseTorrentList_RowWithUnexpectedTypes_KeepsTheTorrent()
    {
        // Unexpected types in a row must not stop the parse of the list.
        const string json = """
        {
            "build": 45816,
            "torrents": [
                [12345, "137", "Ubuntu.iso", "1024000", 1000, 1024000, 0, 1000, 0, 0, -1, 7,
                 5, 50, 5, 50, 1, 0, 0, null, null, null, null, 1700000000, 1700001000, null, "/downloads"]
            ],
            "label": []
        }
        """;

        var response = _parser.ParseTorrentList(json);

        var torrent = response.Torrents.ShouldHaveSingleItem();
        torrent.Hash.ShouldBe("12345");
        torrent.Status.ShouldBe(137);
        torrent.Size.ShouldBe(1024000);
        torrent.ETA.ShouldBe(-1);
        torrent.Label.ShouldBe("7");
        torrent.StatusMessage.ShouldBe(string.Empty);
        torrent.SavePath.ShouldBe("/downloads");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("\"not a number\"")]
    [InlineData("9223372036854775808")]
    [InlineData("1e400")]
    [InlineData("0.5")]
    [InlineData("-0.5")]
    public void ParseTorrentList_RowWithAnUnreadableNumber_ThrowsUTorrentParsingException(string value)
    {
        // An unreadable number must not become 0, because a priority of 0 removes a torrent.
        string json = $$"""
        {
            "build": 45816,
            "torrents": [
                ["HASH123", 137, "Ubuntu.iso", {{value}}, 1000, 1024000, 0, 1000, 0, 0, -1, "linux",
                 5, 50, 5, 50, 1, 0, 0, "", "", "", "stream-id", 1700000000, 1700001000, "", "/downloads"]
            ],
            "label": []
        }
        """;

        Should.Throw<UTorrentParsingException>(() => _parser.ParseTorrentList(json));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("\"low\"")]
    [InlineData("0.5")]
    [InlineData("-99999999999")]
    [InlineData("99999999999")]
    public void ParseFileList_WithAnUnreadablePriority_ThrowsUTorrentParsingException(string priority)
    {
        // An unreadable priority must not look like an unwanted file.
        string json = $$"""
        {
            "build": 45816,
            "files": ["HASH123", [["movie.mkv", 1024000, 1024000, {{priority}}]]]
        }
        """;

        Should.Throw<UTorrentParsingException>(() => _parser.ParseFileList(json));
    }

    [Fact]
    public void ParseFileList_WithAPriorityWithADecimalPoint_KeepsTheFile()
    {
        const string json = """
        {
            "build": 45816,
            "files": ["HASH123", [["movie.mkv", 1024000, 1024000, 2.0]]]
        }
        """;

        _parser.ParseFileList(json).Files.ShouldHaveSingleItem().Priority.ShouldBe(2);
    }

    [Fact]
    public void ParseTorrentList_RowWithADecimalPoint_KeepsTheTorrent()
    {
        const string json = """
        {
            "build": 45816,
            "torrents": [
                ["HASH123", 137, "Ubuntu.iso", 1024000.0, 1000, 1024000, 0, 1000, 0, 0, -1, "linux",
                 5, 50, 5, 50, 1, 0, 0, "", "", "", "stream-id", 1700000000, 1700001000, "", "/downloads"]
            ],
            "label": []
        }
        """;

        var response = _parser.ParseTorrentList(json);

        response.Torrents.ShouldHaveSingleItem().Size.ShouldBe(1024000);
    }

    #endregion

    #region ParseFileList

    [Fact]
    public void ParseFileList_FullRow_PopulatesHashAndFiles()
    {
        // Arrange — files[0] is hash, files[1] is JArray of arrays
        const string json = """
        {
            "files": ["HASH123", [["movie.mkv", 1000, 500, 0], ["sub.srt", 100, 100, 1]]]
        }
        """;

        // Act
        var response = _parser.ParseFileList(json);

        // Assert
        response.Hash.ShouldBe("HASH123");
        response.Files.Count.ShouldBe(2);
        response.Files[0].Name.ShouldBe("movie.mkv");
        response.Files[0].Size.ShouldBe(1000);
        response.Files[0].Downloaded.ShouldBe(500);
        response.Files[0].Priority.ShouldBe(0);
        response.Files[1].Name.ShouldBe("sub.srt");
        response.Files[1].Priority.ShouldBe(1);
    }

    [Fact]
    public void ParseFileList_NumericFieldsAsStrings_StillParsed()
    {
        // Arrange
        const string json = """{"files": ["HASH123", [["movie.mkv", "1000", "500", "0"]]]}""";

        // Act
        var response = _parser.ParseFileList(json);

        // Assert
        var file = response.Files.ShouldHaveSingleItem();
        file.Size.ShouldBe(1000);
        file.Downloaded.ShouldBe(500);
        file.Priority.ShouldBe(0);
    }

    [Fact]
    public void ParseFileList_EmptyFilesArray_HashSetButFilesEmpty()
    {
        // Arrange
        const string json = """{"files": ["HASH", []]}""";

        // Act
        var response = _parser.ParseFileList(json);

        // Assert
        response.Hash.ShouldBe("HASH");
        response.Files.ShouldBeEmpty();
    }

    [Fact]
    public void ParseFileList_HealthyMagnetWithoutMetadata_ReturnsEmptyFiles()
    {
        const string json = """{"build":30470,"files":["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",[]]}""";

        FileListResponse response = _parser.ParseFileList(json);

        response.Files.ShouldNotBeNull();
        response.Files!.ShouldBeEmpty();
    }

    [Fact]
    public void ParseFileList_MissingFilesKey_ReturnsNullFiles()
    {
        const string json = """{"build":30470}""";

        FileListResponse response = _parser.ParseFileList(json);

        response.Files.ShouldBeNull();
    }

    [Fact]
    public void ParseFileList_FileRowShorterThan4Fields_Skipped()
    {
        // Arrange
        const string json = """{"files": ["HASH", [["partial", 100]]]}""";

        // Act
        var response = _parser.ParseFileList(json);

        // Assert
        response.Files.ShouldBeEmpty();
    }

    [Fact]
    public void ParseFileList_MalformedJson_ThrowsUTorrentParsingException()
    {
        // Arrange
        const string json = "{ broken";

        // Act / Assert
        Should.Throw<UTorrentParsingException>(() => _parser.ParseFileList(json));
    }

    [Fact]
    public void ParseFileList_NullBody_ThrowsUTorrentParsingException()
    {
        // Arrange
        const string json = "null";

        // Act / Assert
        Should.Throw<UTorrentParsingException>(() => _parser.ParseFileList(json));
    }

    #endregion

    #region ParseProperties

    [Fact]
    public void ParseProperties_PrivateTorrent_DetectsPexNegativeOne()
    {
        // Arrange — property names match the C# properties; deserialization is case-insensitive.
        const string json = """
        {
            "props": [{
                "Hash": "HASH",
                "Trackers": "http://tracker.example/announce",
                "Pex": -1,
                "SeedRatio": 1500
            }]
        }
        """;

        // Act
        var response = _parser.ParseProperties(json);

        // Assert
        response.Properties.ShouldNotBeNull();
        response.Properties!.Hash.ShouldBe("HASH");
        response.Properties.IsPrivate.ShouldBeTrue();
        response.Properties.SeedRatio.ShouldBe(1500);
        response.Properties.SeedRatioValue.ShouldBe(1.5);
    }

    [Fact]
    public void ParseProperties_EmptyPropsArray_ReturnsNoProperties()
    {
        // Arrange — µTorrent answers this way for a hash it no longer holds
        const string json = """{"props": []}""";

        // Act
        var response = _parser.ParseProperties(json);

        // Assert
        response.Properties.ShouldBeNull();
    }

    [Fact]
    public void ParseProperties_MissingPropsKey_ReturnsNoProperties()
    {
        const string json = """{"build":30470}""";

        PropertiesResponse response = _parser.ParseProperties(json);

        response.Properties.ShouldBeNull();
    }

    [Fact]
    public void ParseProperties_TrackersWithCrLf_SplitsIntoList()
    {
        // Arrange
        const string json = "{\"props\": [{\"Hash\": \"H\", \"Trackers\": \"http://a/announce\\r\\nhttp://b/announce\", \"Pex\": 1}]}";

        // Act
        var response = _parser.ParseProperties(json);

        // Assert
        response.Properties!.TrackerList.Count.ShouldBe(2);
        response.Properties.TrackerList.ShouldContain("http://a/announce");
        response.Properties.TrackerList.ShouldContain("http://b/announce");
    }

    [Fact]
    public void ParseProperties_MalformedJson_ThrowsUTorrentParsingException()
    {
        Should.Throw<UTorrentParsingException>(() => _parser.ParseProperties("{ broken"));
    }

    [Fact]
    public void ParseProperties_NullBody_ThrowsUTorrentParsingException()
    {
        Should.Throw<UTorrentParsingException>(() => _parser.ParseProperties("null"));
    }

    #endregion

    #region ParseLabelList

    [Fact]
    public void ParseLabelList_MixedLabels_PopulatesNonEmpty()
    {
        // Arrange
        const string json = """{"label": [["movies", 3], ["", 0], ["tv", 5]]}""";

        // Act
        var response = _parser.ParseLabelList(json);

        // Assert
        response.Labels.Count.ShouldBe(2);
        response.Labels.ShouldContain("movies");
        response.Labels.ShouldContain("tv");
    }

    [Fact]
    public void ParseLabelList_EmptyLabelArray_ReturnsEmptyList()
    {
        // Arrange
        const string json = """{"label": []}""";

        // Act
        var response = _parser.ParseLabelList(json);

        // Assert
        response.Labels.ShouldBeEmpty();
    }

    [Fact]
    public void ParseLabelList_MalformedJson_ThrowsUTorrentParsingException()
    {
        Should.Throw<UTorrentParsingException>(() => _parser.ParseLabelList("{ broken"));
    }

    [Fact]
    public void ParseLabelList_NullBody_ThrowsUTorrentParsingException()
    {
        Should.Throw<UTorrentParsingException>(() => _parser.ParseLabelList("null"));
    }

    #endregion
}
