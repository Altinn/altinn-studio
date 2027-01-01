using System.Globalization;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>What the user sees when a map has nothing on it.</summary>
internal sealed record MapStart(MapLocation Center, int Zoom);

/// <summary>Something drawn on a map, with a text that belongs to it.</summary>
internal sealed record MapDrawing(IReadOnlyList<MapGeometry> Geometries, string? Label);

/// <summary>Prints maps with a marker and with what is drawn on them.</summary>
internal sealed class MapPrinter(PrintImages images)
{
    // The size of the app's own maps in a PDF, and the closest it goes to what is on them
    private const int Width = 670;
    private const int Height = 470;
    private const int ClosestZoom = 16;

    /// <summary>The room that the app leaves around what is drawn on a map.</summary>
    private const int Padding = 50;

    private const int TileSize = 256;

    /// <summary>Where the app's maps start when the layout does not say: the whole of Norway.</summary>
    public static readonly MapStart Norway = new(new MapLocation(64.888996, 12.8186054), Zoom: 4);

    /// <summary>The app's maps when the layout chooses none, the lowest first.</summary>
    private static readonly IReadOnlyList<MapLayer> _standardLayers =
    [
        new("https://tile.openstreetmap.org/{z}/{x}/{y}.png", "© OpenStreetMap contributors", Type: null),
        new(
            "https://cache.kartverket.no/v1/wmts/1.0.0/topo/default/webmercator/{z}/{y}/{x}.png",
            "© Kartverket",
            Type: null
        ),
    ];

    /// <param name="marker">The place that the user has chosen, or null.</param>
    /// <param name="drawings">What is drawn on the map.</param>
    /// <param name="start">What the map shows when there is nothing on it.</param>
    /// <param name="layers">The layers of the app's map, or null for the standard ones.</param>
    /// <param name="appId">The app's ID.</param>
    public async Task<Map> Print(
        MapLocation? marker,
        IReadOnlyList<MapDrawing> drawings,
        MapStart start,
        IReadOnlyList<MapLayer>? layers,
        string appId
    )
    {
        List<MapGeometry> geometries = [.. drawings.SelectMany(drawing => drawing.Geometries)];
        View view = GetView(marker, geometries, start);

        layers ??= _standardLayers;
        IEnumerable<Task<MapTile>> tiles =
            from layer in layers
            where view.Zoom >= layer.MinZoom && view.Zoom <= layer.MaxZoom
            from row in Enumerable.Range(Tile(view.Top), Tile(view.Top + Height) - Tile(view.Top) + 1)
            // There is nothing above and below the world
            where row >= 0 && row < view.TilesAcross
            from column in Enumerable.Range(Tile(view.Left), Tile(view.Left + Width) - Tile(view.Left) + 1)
            select Fetch(layer, column, row, view, appId);
        IEnumerable<MapLocation> points = geometries
            .Where(geometry => geometry.Kind is MapGeometryKind.Points)
            .SelectMany(GetLocations);
        return new Map(Width, Height, await Task.WhenAll(tiles), GetAttribution(layers))
        {
            Shapes =
            [
                .. geometries
                    .Where(geometry => geometry.Kind is not MapGeometryKind.Points)
                    .Select(geometry => new MapShape(
                        [.. geometry.Parts.Select(part => part.Select(view.Place).ToList())],
                        IsArea: geometry.Kind is MapGeometryKind.Area
                    )),
            ],
            Markers = [.. (marker is { } chosen ? points.Append(chosen) : points).Select(view.Place)],
            Labels = [.. drawings.Select(drawing => GetLabel(drawing, view)).OfType<MapLabel>()],
        };
    }

    private static string GetAttribution(IEnumerable<MapLayer> layers) =>
        string.Join(", ", layers.Select(layer => layer.Attribution).OfType<string>());

    /// <summary>The part of the world that a map shows, in pixels on a web map of the whole world.</summary>
    private readonly record struct View(double Left, double Top, int Zoom)
    {
        /// <summary>How many tiles wide and high the world is.</summary>
        public int TilesAcross => 1 << Zoom;

        public MapPoint Place(MapLocation location)
        {
            MapPoint point = Project(location, Zoom);
            return new MapPoint(point.X - Left, point.Y - Top);
        }
    }

    private static View GetView(MapLocation? marker, IReadOnlyList<MapGeometry> geometries, MapStart start)
    {
        List<MapLocation> locations = [.. geometries.SelectMany(GetLocations)];
        if (marker is { } chosen)
        {
            return Around(Project(chosen, ClosestZoom), ClosestZoom);
        }

        if (locations.Count == 0)
        {
            return Around(Project(start.Center, start.Zoom), start.Zoom);
        }

        Bounds bounds = Bounds.Of(locations.Select(location => Project(location, ClosestZoom)));
        int zoom = ClosestZoom;
        while (zoom > 0 && !(bounds.Width <= Width - 2 * Padding && bounds.Height <= Height - 2 * Padding))
        {
            zoom--;
            bounds = Bounds.Of(locations.Select(location => Project(location, zoom)));
        }

        return Around(bounds.Center, zoom);

        static View Around(MapPoint center, int zoom) => new(center.X - Width / 2d, center.Y - Height / 2d, zoom);
    }

    private readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Right - Left;

        public double Height => Bottom - Top;

        public MapPoint Center => new((Left + Right) / 2, (Top + Bottom) / 2);

        public static Bounds Of(IEnumerable<MapPoint> points) =>
            points.Aggregate(
                new Bounds(double.MaxValue, double.MaxValue, double.MinValue, double.MinValue),
                (bounds, point) =>
                    new Bounds(
                        Math.Min(bounds.Left, point.X),
                        Math.Min(bounds.Top, point.Y),
                        Math.Max(bounds.Right, point.X),
                        Math.Max(bounds.Bottom, point.Y)
                    )
            );
    }

    private static IEnumerable<MapLocation> GetLocations(MapGeometry geometry) =>
        geometry.Parts.SelectMany(part => part);

    /// <summary>The label of a drawing, in the middle of it.</summary>
    private static MapLabel? GetLabel(MapDrawing drawing, View view)
    {
        List<MapPoint> points = [.. drawing.Geometries.SelectMany(GetLocations).Select(view.Place)];
        return drawing.Label is { } text && points.Count > 0 ? new MapLabel(text, Bounds.Of(points).Center) : null;
    }

    private async Task<MapTile> Fetch(MapLayer layer, int column, int row, View view, string appId)
    {
        // To the left and right, the world is repeated
        int columnInWorld = (column % view.TilesAcross + view.TilesAcross) % view.TilesAcross;
        string subdomain = layer.Subdomains is { Count: > 0 } names ? names[(columnInWorld + row) % names.Count] : "";
        string address = layer
            .Url.Replace("{s}", subdomain, StringComparison.Ordinal)
            .Replace("{z}", Text(view.Zoom), StringComparison.Ordinal)
            .Replace("{x}", Text(columnInWorld), StringComparison.Ordinal)
            .Replace("{y}", Text(row), StringComparison.Ordinal);
        if (layer.Type == "WMS")
        {
            address += GetMapRequest(layer, columnInWorld, row, view.Zoom);
        }

        byte[] data = await images.Fetch(address, appId, name: layer.Url);
        return new MapTile(data, column * TileSize - view.Left, row * TileSize - view.Top);

        static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What to ask a web map service for to get a tile. The app's own maps ask in the same way.</summary>
    private static string GetMapRequest(MapLayer layer, int column, int row, int zoom)
    {
        // From the middle of the world to its edges, in the meters of the projection
        const double edge = 20037508.342789244;
        double size = 2 * edge / (1 << zoom);
        double left = column * size - edge;
        double top = edge - row * size;
        string projection = string.CompareOrdinal(layer.Version, "1.3") >= 0 ? "crs" : "srs";
        (string Name, string Value)[] parameters =
        [
            ("service", "WMS"),
            ("request", "GetMap"),
            ("layers", layer.Layers),
            ("styles", ""),
            ("format", layer.Format),
            ("transparent", layer.Transparent ? "true" : "false"),
            ("version", layer.Version),
            ("width", $"{TileSize}"),
            ("height", $"{TileSize}"),
            (projection, "EPSG:3857"),
            ("bbox", string.Create(CultureInfo.InvariantCulture, $"{left},{top - size},{left + size},{top}")),
        ];
        IEnumerable<string> query = parameters.Select(parameter =>
            $"{(layer.Uppercase ? parameter.Name.ToUpperInvariant() : parameter.Name)}={Uri.EscapeDataString(parameter.Value)}"
        );
        return (layer.Url.Contains('?') ? "&" : "?") + string.Join('&', query);
    }

    /// <summary>The place in pixels on a web map of the whole world, which uses the Mercator projection.</summary>
    private static MapPoint Project(MapLocation location, int zoom)
    {
        double worldSize = TileSize * Math.Pow(2, zoom);
        double radians = location.Latitude * Math.PI / 180;
        return new MapPoint(
            (location.Longitude + 180) / 360 * worldSize,
            (1 - Math.Asinh(Math.Tan(radians)) / Math.PI) / 2 * worldSize
        );
    }

    private static int Tile(double pixel) => (int)Math.Floor(pixel / TileSize);
}
