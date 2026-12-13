using System.IO.Compression;
using System.Text.Json;

namespace WC2;

/// <summary>Optional, versioned extension at the end of a normal save file. Old saves remain
/// readable; overwriting a slot without an undo record cannot leave stale sidecar history.</summary>
public sealed partial class PlayerMovementUndo
{
    private const int StorageMagic = 0x554D5631;
    private static readonly JsonSerializerOptions StorageJson = new() { IncludeFields = true };

    public sealed class StoredCountry
    {
        public string Id;
        public int[] Areas, Capitals;
        public bool Defeated, CommanderAlive;
    }
    public sealed class StoredUnit
    {
        public SaveArmyInfo Data;
        public int Owner;
    }
    public sealed class StoredArea
    {
        public int Owner, Count;
        public int[] Armies;
        public int Drafting, MovingIn, MovingFront;
        public float DraftOffset, FrontAngle;
        public float[] Offset, Speed;
        public bool Occupy, Complain;
        public string Commander;
    }
    public sealed class StoredUndo
    {
        public int Version = 1, Source, Player, Turn;
        public StoredCountry[] Countries;
        public StoredUnit[] Units;
        public StoredArea[] Areas;
    }

    private sealed partial class AreaState
    {
        public StoredArea Store(Func<CCountry, int> countryId, Func<CArmy, int> unitId) => new()
        {
            Owner = countryId(Owner), Count = Count, Armies = Armies.Select(unitId).ToArray(),
            Drafting = unitId(Drafting), MovingIn = unitId(MovingIn), MovingFront = unitId(MovingFront),
            DraftOffset = draftOffset, FrontAngle = frontAngle, Offset = offset, Speed = speed,
            Occupy = occupy, Complain = complain, Commander = commander
        };

        public AreaState(CArea area, StoredArea data, Func<int, CCountry> country, Func<int, CArmy> unit)
        {
            Area = area;
            Owner = country(data.Owner);
            Armies = data.Armies.Select(unit).ToArray();
            Count = data.Count;
            Drafting = unit(data.Drafting); MovingIn = unit(data.MovingIn); MovingFront = unit(data.MovingFront);
            draftOffset = data.DraftOffset; frontAngle = data.FrontAngle;
            offset = data.Offset; speed = data.Speed;
            occupy = data.Occupy; complain = data.Complain; commander = data.Commander;
        }
    }

    public void Write(ecFile file, CGameManager manager)
    {
        var ids = units.Keys.Select((unit, index) => (unit, index)).ToDictionary(p => p.unit, p => p.index);
        int UnitId(CArmy unit) => unit == null ? -1 : ids[unit];
        int CountryId(CCountry country) => country == null ? -1 : manager.allCountry.IndexOf(country);
        var data = new StoredUndo
        {
            Source = Source, Player = CountryId(player), Turn = turn,
            Countries = countries.Select(c => new StoredCountry { Id = c.Country.id, Areas = c.Areas,
                Capitals = c.Capitals, Defeated = c.Defeated, CommanderAlive = c.CommanderAlive }).ToArray(),
            Units = units.Values.Select(u => new StoredUnit { Data = u.Data, Owner = CountryId(u.Owner) }).ToArray(),
            Areas = areas.Select(a => a.Store(CountryId, UnitId)).ToArray()
        };
        using var bytes = new MemoryStream();
        using (var zip = new BrotliStream(bytes, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(zip, data, StorageJson);
        byte[] payload = bytes.ToArray();
        file.WriteInt32(StorageMagic);
        file.WriteInt32(payload.Length);
        file.Write(payload, (uint)payload.Length);
    }

    public static byte[] ReadPayload(ecFile file)
    {
        if (file.GetSize() - file.GetCurPos() < 8) return null;
        long start = file.GetCurPos();
        if (file.ReadInt32() != StorageMagic) { file.Seek(start, 0); return null; }
        int length = file.ReadInt32();
        return length > 0 && length <= 32 * 1024 * 1024 && length <= file.GetSize() - file.GetCurPos()
            ? file.ReadBytes(length) : null;
    }

    public static PlayerMovementUndo Load(byte[] payload, CScene scene, CGameManager manager)
    {
        if (payload == null) return null;
        try
        {
            using var input = new MemoryStream(payload, false);
            using var zip = new BrotliStream(input, CompressionMode.Decompress);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = zip.Read(buffer)) > 0)
            {
                if (bytes.Length + read > 64 * 1024 * 1024) return null;
                bytes.Write(buffer, 0, read);
            }
            var data = JsonSerializer.Deserialize<StoredUndo>(bytes.ToArray(), StorageJson);
            if (data == null || data.Version != 1 || data.Turn != manager.currentTurnNumMinusOne
                || data.Areas?.Length != scene.areaList.Count || data.Countries?.Length != manager.allCountry.Count
                || data.Units == null || data.Source < 0 || data.Source >= data.Areas.Length
                || data.Player != manager.currentCountryIndex || data.Player < 0 || data.Player >= data.Countries.Length)
                return null;
            int count = data.Areas.Length;
            bool AreaId(int id) => id >= 0 && id < count;
            bool CountryId(int id) => id >= -1 && id < data.Countries.Length;
            bool UnitId(int id) => id >= -1 && id < data.Units.Length;
            for (int i = 0; i < data.Countries.Length; i++)
            {
                var c = data.Countries[i];
                if (c == null || c.Id != manager.allCountry[i].id || c.Areas == null || c.Capitals == null
                    || !c.Areas.All(AreaId) || !c.Capitals.All(AreaId)) return null;
            }
            foreach (var a in data.Areas)
                if (a == null || !CountryId(a.Owner) || a.Count < 0 || a.Count > 4 || a.Armies?.Length != 4
                    || !a.Armies.All(UnitId) || !UnitId(a.Drafting) || !UnitId(a.MovingIn) || !UnitId(a.MovingFront)
                    || a.Offset?.Length != 2 || a.Speed?.Length != 2
                    || a.Armies.Take(a.Count).Any(id => id < 0)) return null;
            foreach (var u in data.Units)
                if (u?.Data == null || !CountryId(u.Owner) || CObjectDef.Instance().GetArmyDef(u.Data.id) == null)
                    return null;
            return new PlayerMovementUndo(scene, manager, data);
        }
        catch (Exception ex) when (ex is JsonException or IOException or ArgumentException or InvalidOperationException)
        {
            Log("Movement undo extension ignored: " + ex.Message);
            return null;
        }
    }

    private PlayerMovementUndo(CScene scene, CGameManager manager, StoredUndo data)
    {
        this.scene = scene;
        player = manager.allCountry[data.Player];
        Source = data.Source; turn = data.Turn; revision = manager.ActionRevision;
        CCountry Country(int id) => id < 0 ? null : manager.allCountry[id];
        var armies = data.Units.Select(u => new CArmy { basicAbilities = CObjectDef.Instance().GetArmyDef(u.Data.id),
            country = Country(u.Owner) }).ToArray();
        CArmy Unit(int id) => id < 0 ? null : armies[id];
        for (int i = 0; i < armies.Length; i++)
            units.Add(armies[i], (data.Units[i].Data, Country(data.Units[i].Owner)));
        areas = data.Areas.Select((a, i) => new AreaState(scene.GetArea(i), a, Country, Unit)).ToArray();
        countries = data.Countries.Select((c, i) => new CountryState(Country(i), c.Areas, c.Capitals,
            c.Defeated, c.CommanderAlive)).ToArray();
    }
}
