using System.Text.Json;
using FMOpenEditor.Core.Data;
using FMOpenEditor.Core.Definitions;
using FMOpenEditor.Core.Editing;
using FMOpenEditor.Core.Memory;
using FMOpenEditor.Core.Model;

namespace FMOpenEditor.Tests;

/// <summary>
/// List entries picked as the Nth entry of a type (a second nationality) or by a pointer to the record
/// itself or a record it links to (a club's row in a league table).
/// </summary>
public class ListEntryTests
{
    private const nint Module = 0x10000;
    private const nint Heap = 0x20000;

    private const nint Ana = Heap + 0x2000, Ben = Heap + 0x2100;
    private const nint Leaders = Heap + 0x2400, Teamless = Heap + 0x2500;
    private const nint Spain = Heap + 0x2600, Peru = Heap + 0x2680, Chile = Heap + 0x2700;
    private const nint LeadersTeam = Heap + 0x2800;
    private const nint AnaRelations = Heap + 0x3000, Table = Heap + 0x3100;
    private const short NationType = 0x0101, ClubType = 0x0202;

    private static (FakeMemory Mem, LiveDatabase Db) Build()
    {
        var m = new FakeMemory().Map(Module, 0x1000, writable: false).Map(Heap, 0x10000);
        m.I64(Module + 0x800, Heap);            // People: std::vector of record pointers
        m.I64(Module + 0x900, Heap + 0x100);    // Clubs: pointer array + count
        m.I64(Module + 0x980, Heap + 0x180);    // Nations: pointer array + count
        m.I16(Module + 0xA00, 181);
        m.I16(Module + 0xA02, 2026);

        m.I64(Heap, Heap + 0x1000);
        m.I64(Heap + 8, Heap + 0x1010);
        m.I64(Heap + 0x1000, Ana);
        m.I64(Heap + 0x1008, Ben);
        PointerArray(Heap + 0x100, Heap + 0x1100, Leaders, Teamless);
        PointerArray(Heap + 0x180, Heap + 0x1200, Spain, Peru, Chile);
        m.I32(Leaders, 500); m.I32(Teamless, 501);
        m.I32(Spain, 10); m.I32(Peru, 20); m.I32(Chile, 30);

        // Ana's relation list at +0x78: 16-byte entries, a pointer at +0 and a u16 type at +0xA.
        // Spain (nation), Leaders (club), Peru (nation): her nationalities are Spain, then Peru.
        Person(Ana, 1, AnaRelations, (Spain, NationType), (Leaders, ClubType), (Peru, NationType));
        Person(Ben, 2, Heap + 0x3080, (Chile, NationType));

        // A league table both clubs point at (+0x68): 32-byte rows { team*, u8 position at +8, i16 points at +0xA }.
        // Leaders' first team (+0x60) is second on 28 points. The last row names the club itself.
        m.I64(Leaders + 0x60, LeadersTeam);
        m.I64(Leaders + 0x68, Heap + 0x2900);
        m.I64(Teamless + 0x68, Heap + 0x2900);
        m.I64(Heap + 0x2900, Table);
        m.I64(Heap + 0x2908, Table + 4 * 0x20);
        Row(0, Heap + 0x2880, 1, 30);
        Row(1, LeadersTeam, 2, 28);
        Row(2, Heap + 0x28C0, 3, 25);
        Row(3, Leaders, 9, 99);

        var personFields = new Dictionary<string, FieldDef>
        {
            ["Id"] = new() { Offset = "0x0", Type = FieldType.I32 },
            ["Nation"] = Relation(0),
            ["SecondNation"] = Relation(1),
        };
        var clubFields = new Dictionary<string, FieldDef>
        {
            ["Id"] = new() { Offset = "0x0", Type = FieldType.I32 },
            ["Standing.Position"] = Standing(FieldType.U8, "0x8", ["0x60"]),
            ["Standing.Points"] = Standing(FieldType.I16, "0xA", ["0x60"]),
            ["Standing.Played"] = Standing(FieldType.U8, "0x8", []),   // keyed by the club itself
        };
        var def = new GameDefinition
        {
            Version = "test",
            Roots =
            {
                ["People"] = new RootDef { ModuleOffset = "0x800", Deref = ["0x0"] },
                ["Clubs"] = new RootDef { ModuleOffset = "0x900", Deref = ["0x0"] },
                ["Nations"] = new RootDef { ModuleOffset = "0x980", Deref = ["0x0"] },
                ["Clock"] = new RootDef { ModuleOffset = "0xA00" },
            },
            Collections =
            {
                ["Player"] = new CollectionDef { Root = "People" },
                ["Club"] = new CollectionDef { Root = "Clubs", Layout = CollectionLayout.PointerArray, CountOffset = "0x8" },
                ["Nation"] = new CollectionDef { Root = "Nations", Layout = CollectionLayout.PointerArray, CountOffset = "0x8" },
            },
            Structs =
            {
                ["Player"] = personFields,
                ["Club"] = clubFields,
                ["Nation"] = new() { ["Id"] = new() { Offset = "0x0", Type = FieldType.I32 } },
            },
            GameDate = new FieldDef { Offset = "0x0", Type = FieldType.FmDate },
            GameDateRoot = "Clock",
        };
        return (m, new LiveDatabase(m, def, Module, 0x1000, "fake"));

        void PointerArray(nint table, nint array, params nint[] records)
        {
            m.I64(table, array);
            m.I32(table + 8, records.Length);
            for (var i = 0; i < records.Length; i++) m.I64(array + i * 8, records[i]);
        }

        void Person(nint rec, int id, nint list, params (nint Target, short Type)[] relations)
        {
            m.I32(rec, id);
            m.I64(rec + 0x78, list);
            m.I64(rec + 0x80, list + relations.Length * 16);
            for (var i = 0; i < relations.Length; i++)
            {
                m.I64(list + i * 16, relations[i].Target);
                m.I16(list + i * 16 + 0xA, relations[i].Type);
            }
        }

        void Row(int i, nint team, byte position, short points)
        {
            m.I64(Table + i * 0x20, team);
            m.Bytes(Table + i * 0x20 + 8, position);
            m.I16(Table + i * 0x20 + 0xA, points);
        }

        static FieldDef Relation(int occurrence) => new()
        {
            Offset = "0x78",
            Type = FieldType.EntityPtr,
            Entry = new() { Stride = 16, KeyOffset = "0xA", KeyType = FieldType.U16, Key = NationType, Occurrence = occurrence },
        };

        static FieldDef Standing(FieldType type, string valueOffset, List<string> keyPath) => new()
        {
            Offset = "0x0",
            Path = ["0x68"],
            Type = type,
            Entry = new() { Stride = 0x20, KeyOffset = "0x0", KeyPath = keyPath, ValueOffset = valueOffset },
        };
    }

    [Fact]
    public void Picks_the_nth_entry_of_a_type()
    {
        var (_, db) = Build();
        var ana = db.Find(EntityKind.Player, 1)!;
        var ben = db.Find(EntityKind.Player, 2)!;
        Assert.Equal(10, db.Read(ana, "Nation"));
        Assert.Equal(20, db.Read(ana, "SecondNation"));   // the club entry in between is skipped
        Assert.Equal(30, db.Read(ben, "Nation"));
        Assert.Null(db.Read(ben, "SecondNation"));        // only one nation entry
    }

    [Fact]
    public void Writes_a_record_link_into_the_nth_entry()
    {
        var (m, db) = Build();
        var ana = db.Find(EntityKind.Player, 1)!;
        db.Write(ana, "SecondNation", 30);
        Assert.Equal(Chile, m.ReadPointer(AnaRelations + 2 * 16));
        Assert.Equal(NationType, m.ReadInt16(AnaRelations + 2 * 16 + 0xA));   // the type stays
        Assert.Equal(10, db.Read(ana, "Nation"));
        Assert.Equal(Leaders, m.ReadPointer(AnaRelations + 16));

        Assert.Throws<NotSupportedException>(() => db.Write(ana, "SecondNation", 999));               // no such nation
        Assert.Throws<NotSupportedException>(() => db.Write(db.Find(EntityKind.Player, 2)!, "SecondNation", 20));   // no entry to change
    }

    [Fact]
    public void Clearing_the_nth_entry_takes_it_out()
    {
        var (m, db) = Build();
        var ana = db.Find(EntityKind.Player, 1)!;
        db.Write(ana, "SecondNation", null);
        Assert.Null(db.Read(ana, "SecondNation"));
        Assert.Equal(10, db.Read(ana, "Nation"));
        Assert.Equal(AnaRelations + 2 * 16, m.ReadPointer(Ana + 0x80));   // the list is one entry shorter
        Assert.Equal(Leaders, m.ReadPointer(AnaRelations + 16));
    }

    [Fact]
    public void Clearing_an_earlier_match_does_not_shift_other_edits_of_the_same_save()
    {
        var (m, db) = Build();
        var ana = db.Find(EntityKind.Player, 1)!;
        Assert.True(db.WriteOrder(ana, "Nation", null) > db.WriteOrder(ana, "SecondNation", null));
        Assert.Equal(0, db.WriteOrder(ana, "SecondNation", 30));

        // Clear the first nationality and change the second in one save: Peru becomes Chile, Spain goes.
        var changes = new ChangeSet();
        changes.Stage(ana, "Nation", 10, null);
        changes.Stage(ana, "SecondNation", 20, 30);
        Assert.Empty(changes.Commit(db));
        Assert.Equal(30, db.Read(ana, "Nation"));
        Assert.Null(db.Read(ana, "SecondNation"));
        Assert.Equal(Leaders, m.ReadPointer(AnaRelations));
    }

    [Fact]
    public void Finds_the_row_whose_key_points_at_a_linked_record()
    {
        var (m, db) = Build();
        var leaders = db.Find(EntityKind.Club, 500)!;
        Assert.Equal(2, db.Read(leaders, "Standing.Position"));
        Assert.Equal(28, db.Read(leaders, "Standing.Points"));
        Assert.Equal(9, db.Read(leaders, "Standing.Played"));   // an empty key path: the club's own row
        Assert.Null(db.Read(db.Find(EntityKind.Club, 501)!, "Standing.Points"));   // no first team

        db.Write(leaders, "Standing.Points", 31);
        Assert.Equal(31, m.ReadInt16(Table + 0x20 + 0xA));
        Assert.Equal(30, m.ReadInt16(Table + 0xA));
    }

    [Fact]
    public void New_entry_settings_load_from_a_definition_file()
    {
        const string json = """
            { "stride": 16, "keyOffset": "0xA", "keyType": "u16", "key": 257, "occurrence": 1, "keyPath": ["0x60"] }
            """;
        var entry = JsonSerializer.Deserialize<ListEntryDef>(json, GameDefinition.JsonOptions)!;
        Assert.Equal(1, entry.Occurrence);
        Assert.Equal(["0x60"], entry.KeyPath);
        Assert.Equal(257, entry.Key);
    }
}
