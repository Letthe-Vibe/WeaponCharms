using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WeaponCharms;

// Un charm de la lista charms.json
public record Charm
{
    public string Archivo { get; init; } = "";          // nombre del modelo, sin .bundle
    public string Id { get; init; } = "";
    public string Nombre { get; init; } = "";
    public string NombreIngles { get; init; } = "";
    public string Descripcion { get; init; } = "";
    public string DescripcionIngles { get; init; } = "";
    public double Precio { get; init; } = 5000;
    public double PesoKg { get; init; } = 0.02;
    // Papeletas en el sorteo: 0 = nunca sale
    public double Pmc { get; init; } = 10;
    public double Entorno { get; init; } = 10;
}

public record CharmFile
{
    public List<Charm?>? Charms { get; init; }
}

// Lee charms.json. Un charm que ya existio no puede desaparecer: si alguien lo lleva en su perfil, el perfil se romperia
public class Catalog
{
    public const string Folder = "assets/content/items/mods/llavero/";
    public const string Test = "67a0c011eeee3333000000a3", TestModel = "llavero_figura";
    private const string Backup = "charms.guardado.json";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public List<Charm> Charms { get; } = [];
    public List<string> Problems { get; } = [];
    private readonly Dictionary<string, string> _bundles = new(StringComparer.OrdinalIgnoreCase);

    public static Catalog Load(string mod)
    {
        var all = new Catalog();
        all.FindBundles(mod);
        var known = Read(Path.Combine(mod, Backup), out _);
        var list = Read(Path.Combine(mod, "charms.json"), out var problem);
        if (problem != null)
        {
            all.Problems.Add($"charms.json no se pudo leer y se usa la ultima lista buena. {problem}");
            list = known;
            known = null;
        }
        foreach (var charm in list ?? []) all.Add(charm, false);
        foreach (var charm in known ?? []) all.Add(charm, true);
        // El charm de prueba ya esta en perfiles
        if (all.Charms.All(c => c.Id != Test)) all.Charms.Add(new Charm { Archivo = TestModel, Id = Test, Nombre = "Charm de prueba", NombreIngles = "Test charm", Pmc = 0, Entorno = 0 });
        if (problem == null) all.Save(Path.Combine(mod, Backup));
        return all;
    }

    // Archivo del modelo tal como lo pide el juego
    public string? Bundle(string name) => _bundles.GetValueOrDefault(name);

    // El mismo nombre da siempre el mismo id
    public static string IdOf(string file) =>
        "67a0c011eeee3333c" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToLowerInvariant())))[..7];

    private void Add(Charm? charm, bool retired)
    {
        if (charm == null || charm.Archivo is not { Length: > 0 }) return;
        var id = (string.IsNullOrWhiteSpace(charm.Id) ? IdOf(charm.Archivo) : charm.Id).Trim().ToLowerInvariant();
        if (Charms.Any(c => c.Id == id))
        {
            if (!retired) Problems.Add($"{charm.Archivo}: su id ya lo usa otro charm de la lista, se ignora");
            return;
        }
        if (id != Test && !Regex.IsMatch(id, "^67a0c011eeee3333c[0-9a-f]{7}$"))
        {
            Problems.Add($"{charm.Archivo}: id no valido, borra esa linea y se pondra solo");
            return;
        }
        if (Bundle(charm.Archivo) == null)
        {
            Problems.Add($"{charm.Archivo}: no se encuentra su modelo, sale con el de prueba y no aparece en las incursiones");
            retired = true;
        }
        string Or(string? text, string other) => string.IsNullOrWhiteSpace(text) ? other : text;
        var name = Or(charm.Nombre, charm.Archivo);
        const string about = "Un charm para el arma. Necesita una base adhesiva táctica. No cambia sus estadísticas.";
        var described = Or(charm.Descripcion, about);
        Charms.Add(charm with
        {
            Id = id,
            Nombre = name,
            NombreIngles = Or(charm.NombreIngles, name),
            Descripcion = described,
            DescripcionIngles = Or(charm.DescripcionIngles, described == about ? "A charm for your weapon. Needs a tactical adhesive mount. Does not change its stats." : described),
            Precio = Good(charm.Precio, 1, 100_000_000, 5000),
            PesoKg = Good(charm.PesoKg, 0, 10, 0.02),
            Pmc = retired ? 0 : Good(charm.Pmc, 0, 1e9, 0),
            Entorno = retired ? 0 : Good(charm.Entorno, 0, 1e9, 0)
        });
    }

    private static double Good(double value, double min, double max, double normal) => double.IsFinite(value) ? Math.Clamp(value, min, max) : normal;

    // Elige uno segun sus papeletas. roll va de 0 a 1
    public static Charm? Pick(IReadOnlyList<Charm> charms, Func<Charm, double> tickets, double roll)
    {
        var left = charms.Sum(tickets) * roll;
        Charm? last = null;
        foreach (var charm in charms)
        {
            var mine = tickets(charm);
            if (mine <= 0) continue;
            last = charm;
            if (left < mine) return charm;
            left -= mine;
        }
        return last;
    }

    public static double Share(IReadOnlyList<Charm> charms, Func<Charm, double> tickets, Charm charm)
    {
        var total = charms.Sum(tickets);
        return total <= 0 ? 0 : tickets(charm) / total * 100;
    }

    private static List<Charm?>? Read(string file, out string? problem)
    {
        problem = null;
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<CharmFile>(File.ReadAllText(file), Options)?.Charms;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { problem = e.Message; }
        return null;
    }

    private void Save(string file)
    {
        try
        {
            var text = JsonSerializer.Serialize(new CharmFile { Charms = [.. Charms] }, Options);
            if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problems.Add("No se pudo guardar la copia de la lista: " + e.Message); }
    }

    // Los modelos llevan detras un numero que cambia cuando cambia el dibujo: calavera_1a2b3c4d.bundle
    private void FindBundles(string mod)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(mod, "bundles.json")));
            foreach (var entry in json.RootElement.GetProperty("manifest").EnumerateArray())
            {
                var key = entry.GetProperty("key").GetString();
                if (key == null || !key.StartsWith(Folder) || !File.Exists(Path.Combine(mod, "bundles", key))) continue;
                _bundles[Regex.Replace(key[Folder.Length..], @"(_[0-9a-f]{8})?\.bundle$", "")] = key;
            }
        }
        catch (Exception e) { Problems.Add("bundles.json no se pudo leer: " + e.Message); }
    }
}
