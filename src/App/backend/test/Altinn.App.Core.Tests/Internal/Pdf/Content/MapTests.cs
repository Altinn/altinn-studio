using System.Text;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a map shows, and which part of the world.</summary>
public class MapTests
{
    private const string Wkt = "\"geometryType\":\"WKT\",";

    private static async Task<Map> Print(Skjema data, string settings)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                $$"""{"id":"kart","type":"Map","layers":[{"url":"https://kart.eksempel.no/{z}/{x}/{y}.png"}],{{settings}} }"""
            )
            .Build(data);

        return GetMap(document);
    }

    private static Map GetMap(PdfDocument document) =>
        Assert.IsType<Map>(Assert.IsType<Field>(Assert.Single(document.Blocks)).Answer);

    private static Task<Map> PrintDrawings(string settings, params Tegning[] drawings) =>
        Print(
            new Skjema { Tegninger = [.. drawings] },
            $$"""{{settings}}"dataModelBindings":{"geometries":"tegninger"}"""
        );

    [Theory]
    [InlineData("", """{"type":"Kari","coordinates":[10,60]}""")]
    [InlineData("", "nKari")]
    [InlineData(Wkt, "KARI (10 60)")]
    [InlineData(Wkt, "Kari")]
    [InlineData(Wkt, "POINT (10 60) Kari")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION (POINT (10 60), POINT (Kari))")]
    [InlineData(Wkt, "MULTILINESTRING (EMPTY, (10 60, 11 61))")]
    [InlineData(Wkt, "POINT (10 60")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION (POINT (10 60)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION (POINT (10 60), POINT)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION (POINT (10 60), LINESTRING (11 61, 12")]
    [InlineData(Wkt, "POINT")]
    [InlineData(Wkt, "KARI EMPTY")]
    [InlineData(Wkt, "POINT (10 60))")]
    [InlineData(Wkt, "POINT (10 60) POINT (11 61)")]
    [InlineData(Wkt, "POINT (10 60) (11 61)")]
    [InlineData(Wkt, "POINT (10)")]
    [InlineData(Wkt, "POINT (10 60 1 2 3)")]
    [InlineData(Wkt, "POINT (1.2.3 60)")]
    [InlineData(Wkt, "POINT (NaN 60)")]
    [InlineData(Wkt, "POINT (1E999 60)")]
    [InlineData(Wkt, "MULTIPOINT ((10 60, 11 61))")]
    [InlineData(Wkt, "LINESTRING ((10 60), (11 61))")]
    [InlineData(Wkt, "MULTILINESTRING ((10 60, 11 61), 12 62, 13 63)")]
    [InlineData(Wkt, "MULTIPOLYGON ((10 60, 11 60, 11 61, 10 60))")]
    [InlineData(Wkt, "MULTIPOINT ((10 60), EMPTY)")]
    [InlineData(Wkt, "MULTILINESTRING ((10 60, 11 61), EMPTY)")]
    [InlineData(Wkt, "MULTIPOLYGON (((10 60, 11 60, 11 61, 10 60)), EMPTY)")]
    [InlineData(Wkt, "MULTIPOLYGON (((10 60, 11 60, 11 61, 10 60), EMPTY))")]
    public async Task GeometryThatCannotBeRead_StopsThePdf_WithoutItsTextInTheFailure(string settings, string geometry)
    {
        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() =>
            PrintDrawings(settings, new Tegning { Data = geometry })
        );

        Assert.DoesNotContain("Kari", failure.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("geometry", failure.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CollectionsInTooManyLevels_StopThePdf_AndNotTheApp()
    {
        const int levels = 1_000_000;
        string geometry =
            string.Concat(Enumerable.Repeat("GEOMETRYCOLLECTION (", levels))
            + "POINT (10 60)"
            + new string(')', levels);

        await Assert.ThrowsAsync<PdfGenerationException>(() => PrintDrawings(Wkt, new Tegning { Data = geometry }));
    }

    [Theory]
    [InlineData("point(10 60)", """{"type":"Point","coordinates":[10,60]}""")]
    [InlineData("Point M (-10.5 6E1 1)", """{"type":"Point","coordinates":[-10.5,60]}""")]
    [InlineData("MULTIPOINT (10 60, 11 61)", """{"type":"MultiPoint","coordinates":[[10,60],[11,61]]}""")]
    [InlineData(
        "MULTIPOINT Z(10 60 1,(11 61 1),12 62 1)",
        """{"type":"MultiPoint","coordinates":[[10,60],[11,61],[12,62]]}"""
    )]
    [InlineData(
        "LINESTRING ZM(10 60 1 2,\r\n\t11 61 1 2)",
        """{"type":"LineString","coordinates":[[10,60],[11,61]]}"""
    )]
    [InlineData(
        "MULTILINESTRING ((10 60, 11 61), (12 62, 13 63))",
        """{"type":"MultiLineString","coordinates":[[[10,60],[11,61]],[[12,62],[13,63]]]}"""
    )]
    [InlineData(
        "MULTIPOLYGON (((10 60, 14 60, 14 64, 10 60), (12 61, 13 61, 13 62, 12 61)), ((20 60, 21 60, 21 61, 20 60)))",
        """{"type":"MultiPolygon","coordinates":[[[[10,60],[14,60],[14,64],[10,60]],[[12,61],[13,61],[13,62],[12,61]]],[[[20,60],[21,60],[21,61],[20,60]]]]}"""
    )]
    [InlineData(
        "GEOMETRYCOLLECTION (POINT (10 60), GEOMETRYCOLLECTION (LINESTRING (11 61, 12 62), POINT (13 63)), POINT (14 64))",
        """{"type":"GeometryCollection","geometries":[{"type":"Point","coordinates":[10,60]},{"type":"LineString","coordinates":[[11,61],[12,62]]},{"type":"Point","coordinates":[13,63]},{"type":"Point","coordinates":[14,64]}]}"""
    )]
    public async Task Wkt_IsDrawnWhereTheSameGeoJsonIs(string wkt, string geoJson)
    {
        Map expected = await PrintDrawings("", new Tegning { Data = geoJson });

        Map map = await PrintDrawings(Wkt, new Tegning { Data = wkt });

        AssertSameDrawing(expected, map);
    }

    [Theory]
    [InlineData(Wkt, "POLYGON ((10 60, 11 60, 11 61, 10 61, 10 60), (10.4 60.4, 10.6 60.4, 10.5 60.6, 10.4 60.4))")]
    [InlineData(
        Wkt,
        "GEOMETRYCOLLECTION Z (POLYGON Z ((10 60 1, 11 60 1, 11 61 1, 10 61 1, 10 60 1), (10.4 60.4 1, 10.6 60.4 1, 10.5 60.6 1, 10.4 60.4 1)))"
    )]
    [InlineData(
        "",
        """{"type":"Polygon","coordinates":[[[10,60],[11,60],[11,61],[10,61],[10,60]],[[10.4,60.4],[10.6,60.4],[10.5,60.6],[10.4,60.4]]]}"""
    )]
    [InlineData(
        "",
        """{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[10,60],[11,60],[11,61],[10,61],[10,60]],[[10.4,60.4],[10.6,60.4],[10.5,60.6],[10.4,60.4]]]}}]}"""
    )]
    public async Task Area_IsInTheMiddleOfTheMap_WithTheHolesInIt(string settings, string geometry)
    {
        Map map = await PrintDrawings(settings, new Tegning { Data = geometry });

        MapShape shape = Assert.Single(map.Shapes);
        Assert.True(shape.IsArea);
        Assert.Equal([5, 4], shape.Lines.Select(line => line.Count));
        IReadOnlyList<MapPoint> outline = shape.Lines[0];
        Assert.Equal(map.Width, outline[0].X + outline[2].X, precision: 3);
        Assert.Equal(map.Height, outline[0].Y + outline[2].Y, precision: 3);
        // As close as there is room for with 50 pixels on each side
        double height = outline[0].Y - outline[2].Y;
        Assert.InRange(height, (map.Height - 100) / 2d, map.Height - 100);
    }

    [Fact]
    public async Task PointsAndLines_AreMarkersAndLines_WithTheirLabels()
    {
        Map map = await PrintDrawings(
            "",
            new Tegning { Data = """{"type":"Point","coordinates":[10,60]}""", Label = "Her" },
            new Tegning { Data = """{"type":"LineString","coordinates":[[10,60],[11,60]]}""" },
            new Tegning { Data = """{"type":"Point","coordinates":[90,0]}""", IsHidden = true }
        );

        MapPoint marker = Assert.Single(map.Markers);
        MapShape line = Assert.Single(map.Shapes);
        Assert.False(line.IsArea);
        Assert.Equal(marker, Assert.Single(line.Lines)[0]);
        Assert.Equal(new MapLabel("Her", marker), Assert.Single(map.Labels));
    }

    [Theory]
    [InlineData("", """{"type":"Feature","geometry":null}""")]
    [InlineData("", """{"type":"Point","coordinates":[]}""")]
    [InlineData("", """{"type":"Polygon","coordinates":[]}""")]
    [InlineData("", """{"type":"Polygon","coordinates":[[]]}""")]
    [InlineData(Wkt, "POLYGON EMPTY")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION EMPTY")]
    public async Task GeometryWithoutCoordinates_LeavesTheOthersOnTheMap(string settings, string empty)
    {
        string point = settings == "" ? """{"type":"Point","coordinates":[10,60]}""" : "POINT (10 60)";

        Map map = await PrintDrawings(
            settings,
            new Tegning { Data = empty, Label = "Tom" },
            new Tegning { Data = point }
        );

        Assert.Single(map.Markers);
        Assert.Empty(map.Shapes);
        Assert.Empty(map.Labels);
    }

    [Theory]
    [InlineData("", """{"type":"MultiLineString","coordinates":[[],[[10,60],[11,61]]]}""")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION (POINT EMPTY, LINESTRING (10 60, 11 61), GEOMETRYCOLLECTION EMPTY)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION Z (POLYGON Z EMPTY, LINESTRING Z (10 60 1, 11 61 1), POINT Z EMPTY)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION Z(POINT ZEMPTY, LINESTRING Z(10 60 1, 11 61 1), POINT ZEMPTY)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION M(POINT MEMPTY, LINESTRING M(10 60 1, 11 61 1), POINT MEMPTY)")]
    [InlineData(Wkt, "GEOMETRYCOLLECTION ZM(POINT ZMEMPTY, LINESTRING ZM(10 60 1 2, 11 61 1 2), POINT ZMEMPTY)")]
    public async Task EmptyPartOfADrawing_LeavesTheOtherParts(string settings, string geometry)
    {
        Map expected = await PrintDrawings(
            "",
            new Tegning { Data = """{"type":"LineString","coordinates":[[10,60],[11,61]]}""" }
        );

        Map map = await PrintDrawings(settings, new Tegning { Data = geometry });

        AssertSameDrawing(expected, map);
    }

    [Fact]
    public async Task ChosenPlace_IsInTheMiddle_WhateverIsDrawn()
    {
        Map map = await Print(
            new Skjema { Navn = "59.9139,10.7522", Tegninger = [new Tegning { Data = "POINT (10 60)" }] },
            """
            "geometryType":"WKT","dataModelBindings":{"simpleBinding":"navn","geometries":"tegninger"}
            """
        );

        Assert.Equal(2, map.Markers.Count);
        Assert.Equal(new MapPoint(map.Width / 2d, map.Height / 2d), map.Markers[1]);
        Assert.NotNull(map.Location);
    }

    [Fact]
    public async Task MapWithNothingOnIt_ShowsWhatTheLayoutSays()
    {
        Map map = await PrintDrawings(
            "\"centerLocation\":{\"latitude\":59.9139,\"longitude\":[\"plus\",10,0.7522]},\"zoom\":16,"
        );

        Assert.Equal(
            [
                "16/34724/19062",
                "16/34725/19062",
                "16/34726/19062",
                "16/34724/19063",
                "16/34725/19063",
                "16/34726/19063",
            ],
            map.Tiles.Select(GetPlace)
        );
        Assert.Empty(map.Markers);
        Assert.Null(map.Location);
    }

    [Fact]
    public async Task MapThatIsLargerThanTheWorld_RepeatsItToTheLeftAndRight()
    {
        Map map = await PrintDrawings("\"centerLocation\":{\"latitude\":0,\"longitude\":0},\"zoom\":0,");

        Assert.Equal(["0/0/0", "0/0/0", "0/0/0"], map.Tiles.Select(GetPlace));
        Assert.Equal([-49, 207, 463], map.Tiles.Select(tile => tile.X));
    }

    [Fact]
    public async Task Tiles_AreSharedBetweenTheSubdomains()
    {
        Map map = await PrintLayer(
            """{"url":"https://{s}.kart.eksempel.no/{z}/{x}/{y}.png","subdomains":["a","b"]}""",
            zoom: 1
        );

        Assert.All(
            map.Tiles.Select(tile => new Uri(Encoding.UTF8.GetString(tile.Data))),
            tile =>
            {
                int[] place = [.. tile.Segments[2..].Select(part => part[0] - '0')];
                Assert.Equal(place.Sum() % 2 == 0 ? "a.kart.eksempel.no" : "b.kart.eksempel.no", tile.Host);
            }
        );
    }

    [Theory]
    [InlineData(5, "", true)]
    [InlineData(5, ",\"minZoom\":5,\"maxZoom\":5", true)]
    [InlineData(5, ",\"minZoom\":6", false)]
    [InlineData(5, ",\"maxZoom\":4", false)]
    [InlineData(18, "", true)]
    [InlineData(19, "", false)]
    public async Task Layer_IsOnlyShownWithinItsZoomLevels(int zoom, string settings, bool isShown)
    {
        Map map = await PrintLayer($$"""{"url":"https://kart.eksempel.no/{z}/{x}/{y}.png"{{settings}}}""", zoom);

        Assert.Equal(isShown, map.Tiles.Count > 0);
    }

    [Theory]
    [InlineData(
        """{"type":"WMS","url":"https://wms.eksempel.no/kart","layers":"grenser,hus"}""",
        "https://wms.eksempel.no/kart?service=WMS&request=GetMap&layers=grenser%2Chus&styles=&format=image%2Fjpeg"
            + "&transparent=false&version=1.1.1&width=256&height=256&srs=EPSG%3A3857"
            + "&bbox=0%2C0%2C20037508.342789244%2C20037508.342789244"
    )]
    [InlineData(
        """{"type":"WMS","url":"https://wms.eksempel.no/?kart=1","layers":"hus","format":"image/png","version":"1.3.0","transparent":true,"uppercase":true}""",
        "https://wms.eksempel.no/?kart=1&SERVICE=WMS&REQUEST=GetMap&LAYERS=hus&STYLES=&FORMAT=image%2Fpng"
            + "&TRANSPARENT=true&VERSION=1.3.0&WIDTH=256&HEIGHT=256&CRS=EPSG%3A3857"
            + "&BBOX=0%2C0%2C20037508.342789244%2C20037508.342789244"
    )]
    public async Task WebMapService_IsAskedForEachTile_AsInTheForm(string layer, string expected)
    {
        Map map = await PrintLayer(layer, zoom: 1);

        // The first one is the north-eastern quarter of the world, to the left of the others
        Assert.Equal(expected, Encoding.UTF8.GetString(map.Tiles[0].Data));
    }

    private static void AssertSameDrawing(Map expected, Map map)
    {
        // The rest is relative to the map, which a drawing is always in the middle of. A tile has its address as its data.
        Assert.Equal(expected.Tiles.SelectMany(tile => tile.Data), map.Tiles.SelectMany(tile => tile.Data));
        Assert.Equal(expected.Markers, map.Markers);
        Assert.Equal(expected.Shapes.Select(shape => shape.IsArea), map.Shapes.Select(shape => shape.IsArea));
        Assert.Equal(expected.Shapes.Select(shape => shape.Lines), map.Shapes.Select(shape => shape.Lines));
    }

    private static async Task<Map> PrintLayer(string layer, int zoom)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout($$"""{"id":"kart","type":"Map","layers":[{{layer}}],"zoom":{{zoom}}}""")
            .Build(new Skjema());

        return GetMap(document);
    }

    private static string GetPlace(MapTile tile) =>
        new Uri(Encoding.UTF8.GetString(tile.Data))
            .AbsolutePath.Trim('/')
            .Replace(".png", "", StringComparison.Ordinal);

    [Fact]
    public async Task MapWithoutAChosenPlace_IsNoAnswer_WhateverIsDrawn()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"kart","type":"Map","geometryType":"WKT","dataModelBindings":{"simpleBinding":"navn","geometries":"tegninger"} }
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","hideEmptyFields":true}""")
            .Build(new Skjema { Tegninger = [new Tegning { Data = "POINT (10 60)" }] });

        Assert.Empty(document.Blocks);
    }
}
