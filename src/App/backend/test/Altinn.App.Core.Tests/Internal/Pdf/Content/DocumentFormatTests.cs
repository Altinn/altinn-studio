using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>
/// Keeps examples of what this version of the app library sends to the PDF service, whose own tests print them.
/// </summary>
public class DocumentFormatTests
{
    /// <summary>
    /// The number of the newest file with examples. Released apps go on sending what they did, so when the format changes,
    /// use the next number and let the file of a released version be as it is.
    /// </summary>
    private const int Format = 1;

    private static readonly byte[] _image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg=="
    );

    /// <summary>Every kind of answer with only what it must have.</summary>
    private static readonly Answer[] _leastAnswers =
    [
        new Value("Kari"),
        new Label("Rød"),
        new NoAnswer("Ikke svart"),
        new LabelList([]),
        new Choices([]),
        new FileTransfer("fil.pdf", "ID: 1", "Sendt", "success"),
        new Picture(_image, null),
        new Map(650, 300, [], "Kartverket"),
    ];

    /// <summary>Every kind of answer with everything that it can have.</summary>
    private static readonly Answer[] _mostAnswers =
    [
        new Value("Kari\nNordmann"),
        new Label("**Rød**"),
        new NoAnswer("Ikke svart"),
        new LabelList(["Norsk", "Samisk"]),
        new Choices([new Choice("Rød", IsChosen: true), new Choice("Blå", IsChosen: false)])
        {
            IsSingle = true,
            IsRow = true,
            ChosenAlt = "Valgt",
            NotChosenAlt = "Ikke valgt",
        },
        new FileTransfer("fil.pdf", "ID: 1", "Sendt", "success"),
        new Picture(_image, "hus.png"),
        new Map(650, 300, [new MapTile(_image, 10, 20)], "Kartverket")
        {
            Shapes =
            [
                new MapShape(
                    [
                        [new MapPoint(1, 2), new MapPoint(30, 40), new MapPoint(5, 60)],
                    ],
                    IsArea: true
                ),
            ],
            Markers = [new MapPoint(50, 50)],
            Labels = [new MapLabel("Hytta", new MapPoint(60, 60))],
            Location = "Oslo",
        },
    ];

    /// <summary>Every kind of block with only what it must have.</summary>
    private static readonly Block[] _least =
    [
        new Heading(2, "Overskrift"),
        new Text("Tekst"),
        new Html("<p>Nettside</p>"),
        new Link("Lenke", "https://example.com"),
        new Divider(),
        new Notice(NoticeKind.Panel, "info", null, null),
        .. _leastAnswers.Select(answer => new Field(null, null, answer)),
        new Attachment("fil.pdf"),
        new Signature("Kari Nordmann", "Signert 25.12.2026"),
        new Facts([]),
        new Group([]),
        new Rows([]),
        new Table(TableKind.Standard, []),
        new Image(null, null),
    ];

    /// <summary>Every kind of block with everything that it can have.</summary>
    private static readonly Block[] _most =
    [
        new Heading(2, "Overskrift")
        {
            Width = 12,
            BreakBefore = true,
            BreakAfter = true,
        },
        new Text("Tekst") { Width = 6 },
        new Html("<p>Nettside</p>") { Width = 6 },
        new Link("Lenke", "https://example.com") { Width = 6 },
        new Divider { Width = 12 },
        .. Enum.GetValues<NoticeKind>()
            .Select(kind => new Notice(kind, "warning", "Tittel", "Tekst") { Width = 6, IconAlt = "Advarsel" }),
        new Notice(NoticeKind.Panel, "warning", "Tittel", "Tekst") { Width = 6, HasNoIcon = true },
        .. Enum.GetValues<FieldKind>()
            .Select(kind => new Field("Navn", "Beskrivelse", new Value("Kari")) { Width = 6, Kind = kind }),
        .. Enum.GetValues<LabelPlacement>()
            .Select(placement => new Field("Navn", "Beskrivelse", new Value("Kari"))
            {
                Width = 6,
                LabelPlacement = placement,
            }),
        .. _mostAnswers.Select(answer => new Field("Navn", "Beskrivelse", answer) { Width = 6 }),
        new Attachment("fil.pdf") { Width = 6, IsLink = true },
        new Signature("Kari Nordmann", "Signert 25.12.2026") { Width = 6 },
        new Facts([new Fact("Referanse", "1234")]) { Width = 6, HasStrongValues = true },
        .. Enum.GetValues<GroupKind>()
            .Select(kind => new Group([
                new Text("Innhold"),
                .. _mostAnswers.Select(answer => new Field("Navn", null, answer)),
            ])
            {
                Kind = kind,
                Width = 6,
                Title = "Gruppe",
                TitleLevel = 3,
                Description = "Beskrivelse",
            }),
        new Rows([
            [new Field("Navn", null, new Value("Kari"))],
            [new Field("Navn", null, new Value("Ola"))],
        ])
        {
            Width = 6,
            Title = "Personer",
            Description = "Beskrivelse",
            IsNested = true,
        },
        .. Enum.GetValues<TableKind>()
            .Select(kind => new Table(
                kind,
                [
                    new TableRow([
                        Cells.Text("Navn") with
                        {
                            Description = "Beskrivelse",
                        },
                        .. Enum.GetValues<Alignment>()
                            .Select(alignment => Cells.Text($"{alignment}") with { Align = alignment }),
                    ])
                    {
                        IsHeader = true,
                    },
                    new TableRow([Cells.Value("Kari") with { ColumnSpan = 4 }]) { IsTotal = true, IsReadOnly = true },
                    .. _mostAnswers.Select(answer => new TableRow([new TableCell([new Field(null, null, answer)])])),
                ]
            )
            {
                Width = 6,
                Title = "Tabell",
                Description = "Beskrivelse",
                Widths = [0.25, null, null, null],
            }),
        new Image(_image, "Et bilde")
        {
            Width = 6,
            Scale = 0.5,
            MaxWidth = 100,
            Align = Alignment.Center,
        },
    ];

    private static readonly PdfDocument _documentWithMost = new()
    {
        Language = "nb",
        Name = "Skjema",
        Heading = "Skjema",
        Owner = "Etaten",
        Logo = new Logo(_image, "Logoen", LogoSize.Medium, "Etaten"),
        Footer = new Footer("Forhåndsvisning", "Skjema", "25.12.2026 12:00", "1234"),
        Blocks = _most,
    };

    private static readonly PdfDocument _documentWithLeast = new()
    {
        Language = "nb",
        Name = "Skjema",
        Blocks = _least,
    };

    [Fact]
    public Task WhatTheServiceGets_IsInTheNewestExamples()
    {
        IEnumerable<PdfDocument> documents =
        [
            _documentWithLeast,
            _documentWithMost,
            .. new[] { LogoSize.Small, LogoSize.Large }.Select(size =>
                _documentWithLeast with
                {
                    Logo = new Logo(_image, null, size, null),
                    Footer = new Footer(null),
                    Blocks = [],
                }
            ),
        ];
        string json = JsonSerializer.Serialize(
            documents,
            new JsonSerializerOptions(PdfDocument.JsonOptions) { WriteIndented = true, NewLine = "\n" }
        );

        return Verify(json, "json")
            .UseDirectory("../../../../../../../Runtime/pdf3/printer/tests/documents")
            .UseFileName($"{Format}");
    }

    [Fact]
    public void Examples_HaveEverythingInTheFormat()
    {
        HashSet<string> format =
        [
            .. new[] { typeof(Block), typeof(Answer) }
                .SelectMany(type => type.GetCustomAttributes<JsonDerivedTypeAttribute>())
                .Select(attribute => attribute.DerivedType.Name),
        ];
        HashSet<string> examples = [];
        Visit(_documentWithMost);
        examples.UnionWith(["LogoSize.Small", "LogoSize.Large"]);

        Assert.Empty(format.Except(examples));

        void Visit(object value)
        {
            Type type = value.GetType();
            JsonTypeInfo json = JsonSerializerOptions.Web.GetTypeInfo(type);
            examples.Add(type.Name);
            if (type.IsEnum)
            {
                format.UnionWith(Enum.GetNames(type).Select(name => $"{type.Name}.{name}"));
                examples.Add($"{type.Name}.{value}");
            }
            else if (json.Kind is JsonTypeInfoKind.Enumerable)
            {
                foreach (object? item in (IEnumerable)value)
                {
                    if (item is not null)
                    {
                        Visit(item);
                    }
                }
            }

            foreach (JsonPropertyInfo property in json.Properties.Where(property => property.Get is not null))
            {
                string name = $"{type.Name}.{property.Name}";
                format.Add(name);
                if (property.Get!(value) is { } part and not ICollection { Count: 0 })
                {
                    examples.Add(name);
                    Visit(part);
                }
            }
        }
    }
}
