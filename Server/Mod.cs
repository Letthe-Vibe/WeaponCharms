using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Modding.Custom;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace WeaponCharms;

public record Metadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.letthezoka.weaponcharms";
    public string Name { get; init; } = "WeaponCharms";
    public string Author { get; init; } = "lettheZoka";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("1.1.0");
    public Range SptVersion { get; init; } = new("~5.0.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public bool HasPrepatcher { get; init; }
    public string License { get; init; } = "MIT";
}

// Crea el soporte y los charms de charms.json. El soporte va en cualquier arma; el llavero, solo en el soporte
[Injectable(InjectionType.Singleton, OnLoadOrder.Preload - 1)]
public class Keychain(CustomItemService items, ItemConfig itemConfig, LocaleTable locales, ModHelper mods) : IOnLoad
{
    // El cliente busca estos mismos nombres
    public const string MountSlot = "mod_charm";       // ranura del arma
    public const string CharmSlot = "mod_keychain";    // ranura del soporte
    // Mas sitio en la base para dogtags: el primero va en la de siempre. El cliente ensena una sola casilla
    public static readonly string[] TagSlots = ["mod_keychain_2", "mod_keychain_3"];
    private const string DogtagNode = "6aa0113024680d57d406b661";
    public static readonly MongoId MountId = new("67a0c011eeee3333000000b1");
    // Llaveros comprados con versiones anteriores: siguen valiendo, con el modelo nuevo, para no romper perfiles
    private static readonly MongoId[] OldCharms = [new("67a0c011eeee3333000000a1"), new("67a0c011eeee3333000000a2")];
    private const string WeaponRoot = "5422acb9af1c889c16000029";
    public static bool Ready { get; private set; }
    // Los que se han podido crear
    public static IReadOnlyList<Charm> Charms { get; private set; } = [];

    private bool Create(MongoId id, string itemName, string bundle, double weight, int price, List<Slot> slots, LocaleDetails es, LocaleDetails en)
    {
        var result = items.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = new MongoId("6193d3be7c6c7b169525f0da"), // accesorio pequeno sin ranuras propias
            ParentId = new MongoId("5a74651486f7744e73386dd1"),       // AuxiliaryMod
            NewId = id,
            NewItemName = itemName,
            HandbookParentId = "5b5f74cc86f77447ec5d770a",
            HandbookPriceRoubles = price,
            AddToFleaPriceDb = false,
            AddToWeaponShelf = false,
            OverrideProperties = new TemplateItemProperties
            {
                Prefab = new Prefab { Path = bundle, Rcid = "" },
                Weight = weight,
                ItemSound = id == MountId ? "mod" : "jewelry",
                Ergonomics = 0,
                Recoil = 0,
                // En una incursion el charm se engancha y desengancha; la base se queda pegada
                RaidModdable = id != MountId,
                ToolModdable = true,
                CanSellOnRagfair = false,
                Slots = slots
            },
            Locales = new Dictionary<string, LocaleDetails> { ["en"] = en, ["es"] = es, ["es-mx"] = es }
        }, typeof(Keychain).Assembly);
        if (result.Success != true)
        {
            Console.WriteLine($"[WeaponCharms] No se pudo crear {itemName}: " + string.Join("; ", result.Errors ?? []));
            return false;
        }

        // Que no aparezca como botin ni recompensa. Los llaveros los reparte Botin.cs, con sus propios porcentajes
        itemConfig.Blacklist.Add(id);
        if (id == MountId || OldCharms.Contains(id)) itemConfig.LootableItemBlacklist.Add(id);
        itemConfig.RewardItemBlacklist.Add(id);
        return true;
    }

    private static Slot NewSlot(string name, MongoId id, MongoId parent, params MongoId[] accepts) => new()
    {
        Name = name,
        Id = id,
        Parent = parent,
        Properties = new SlotProperties { Filters = [new SlotFilter { Filter = [.. accepts], Shift = 0 }] },
        Required = false,
        MergeSlotWithChildren = false,
        Prototype = "55d30c4c4bdc2db4468b457e"
    };

    // Las que se usan con las manos y admiten piezas: fuera bengalas, lanzacohetes de un tiro y armas fijas
    private static bool IsWeapon(TemplateTable templates, TemplateItem item)
    {
        if (item.Type != "Item" || item.Properties is not { } p || p.Slots?.Any() != true || p.IsStationaryWeapon == true || p.IsOneoff == true) return false;
        for (var parent = item.Parent; templates.Items.TryGetValue(parent, out var node); parent = node.Parent)
        {
            if (node.Name == "StationaryWeapon") return false;
            if (node.Id == WeaponRoot) return true;
        }
        return false;
    }

    // Se puede repetir: solo toca las armas que aun no tienen la ranura
    public static int AddSlots(TemplateTable templates)
    {
        var added = 0;
        foreach (var weapon in templates.Items.Values.Where(i => IsWeapon(templates, i)).ToList())
        {
            var slots = weapon.Properties!.Slots!;
            if (slots.Any(s => s.Name == MountSlot)) continue;
            // El id de la ranura sale del id del arma, asi es siempre el mismo
            var slotId = new MongoId("67a0c0" + weapon.Id.ToString()[6..]);
            weapon.Properties.Slots = [.. slots, NewSlot(MountSlot, slotId, weapon.Id, MountId)];
            added++;
        }
        return added;
    }

    // La base admite un charm o hasta tres dogtags, no las dos cosas
    public static int AddDogtags(TemplateTable templates)
    {
        var tags = templates.Items.Values.Where(i => i.Type == "Item" && i.Parent == new MongoId(DogtagNode)).Select(i => i.Id).ToList();
        foreach (var slot in templates.Items[MountId].Properties!.Slots!)
        {
            var filter = slot.Properties!.Filters!.First();
            filter.Filter = [.. filter.Filter!, .. tags];
        }
        foreach (var id in Charms.Select(c => new MongoId(c.Id)).Concat(OldCharms))
            if (templates.Items.TryGetValue(id, out var charm)) charm.Properties!.ConflictingItems = [.. charm.Properties.ConflictingItems ?? [], .. tags];
        return tags.Count;
    }

    public Task OnLoadAsync(CancellationToken token)
    {
        LocaleDetails Text(string name, string shortName, string text) => new() { Name = name, ShortName = shortName, Description = text };
        var list = Catalog.Load(mods.GetAbsolutePathToModFolder(typeof(Keychain).Assembly));
        foreach (var problem in list.Problems) Console.WriteLine("[WeaponCharms] AVISO: " + problem);
        var test = list.Bundle(Catalog.TestModel) ?? Catalog.Folder + Catalog.TestModel + ".bundle";

        var hook = NewSlot(CharmSlot, new MongoId("67a0c011eeee333300000201"), MountId, [.. list.Charms.Select(c => new MongoId(c.Id)), .. OldCharms]);
        if (!Create(MountId, "charm_mount_adhesive", list.Bundle("soporte_adhesivo") ?? Catalog.Folder + "soporte_adhesivo.bundle", 0.005, 2000,
                [hook, .. TagSlots.Select((name, i) => NewSlot(name, new MongoId($"67a0c011eeee33330000020{i + 2}"), MountId))],
                Text("Base adhesiva táctica", "Base", "Placa metálica con anilla y adhesivo acrílico de alta resistencia para colgar un charm. Se fija a cualquier superficie plana y limpia del arma, y soporta calor y retroceso. Incluye láminas de repuesto para cambiarla de sitio."),
                Text("Tactical adhesive mount", "Mount", "Metal plate with a ring and high-strength acrylic adhesive for hanging a charm. Bonds to any flat, clean surface on a weapon and withstands heat and recoil. Includes spare adhesive pads so it can be moved."))) return Task.CompletedTask;

        var made = new List<Charm>();
        foreach (var charm in list.Charms)
            if (Create(new MongoId(charm.Id), "charm_" + charm.Archivo, list.Bundle(charm.Archivo) ?? test, charm.PesoKg, (int)charm.Precio, [],
                    Text(charm.Nombre, "Charm", charm.Descripcion), Text(charm.NombreIngles, "Charm", charm.DescripcionIngles))) made.Add(charm);
        for (var i = 0; i < OldCharms.Length; i++)
            Create(OldCharms[i], "keychain_test_" + (i + 1), test, 0.02, 5000, [],
                Text("Charm de prueba (antiguo)", "Charm", "Un charm para el arma. Necesita una base adhesiva táctica. No cambia sus estadísticas."),
                Text("Test charm (old)", "Charm", "A charm for your weapon. Needs a tactical adhesive mount. Does not change its stats."));
        Charms = made;
        Console.WriteLine($"[WeaponCharms] {made.Count} charms. De cada 100 que salgan:");
        foreach (var charm in made)
            Console.WriteLine($"[WeaponCharms]   {charm.Nombre}: PMC {Catalog.Share(made, c => c.Pmc, charm):0.#}, entorno {Catalog.Share(made, c => c.Entorno, charm):0.#}");

        // Nombres de las ranuras en la pantalla de modificar el arma
        foreach (var (language, text) in locales.Global)
        {
            var spanish = language.StartsWith("es", StringComparison.OrdinalIgnoreCase);
            text.AddTransformer(data =>
            {
                data![MountSlot.ToUpperInvariant()] = spanish ? "SOPORTE" : "MOUNT";
                data[CharmSlot.ToUpperInvariant()] = "CHARM";
                foreach (var name in TagSlots) data[name.ToUpperInvariant()] = "DOGTAG";
                return data;
            });
        }

        Ready = true;
        return Task.CompletedTask;
    }
}

// Mechanic (nivel 1) vende el soporte. Los llaveros hay que encontrarlos
[Injectable(InjectionType.Singleton, 700001)]
public class Shop(TradersTable traders, TemplateTable templates) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken token)
    {
        if (!Keychain.Ready) return Task.CompletedTask;
        // Aqui y no antes: otros mods copian las armas del juego al arrancar, y los hay que fallan con una ranura que no conocen.
        // Asi tambien la llevan las armas que ellos anaden
        Console.WriteLine($"[WeaponCharms] Ranura de soporte en {Keychain.AddSlots(templates)} armas");
        Console.WriteLine($"[WeaponCharms] La base admite {Keychain.AddDogtags(templates)} dogtags");

        Sell(new("67a0c011eeee333300000001"), Keychain.MountId, 2000);
        Console.WriteLine("[WeaponCharms] Mechanic (nivel 1) vende el soporte (2000)");
        return Task.CompletedTask;
    }

    private void Sell(MongoId offer, MongoId item, int price)
    {
        var assort = traders[Traders.MECHANIC].Assort;
        assort.Items.RemoveAll(i => i.Id == offer);
        assort.Items.Add(new Item
        {
            Id = offer,
            Template = item,
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 999999 }
        });
        assort.LoyalLevelItems[offer] = 1;
        assort.BarterScheme[offer] = [[new BarterScheme { Template = ItemTpl.MONEY_ROUBLES, Count = price }]];
    }
}
