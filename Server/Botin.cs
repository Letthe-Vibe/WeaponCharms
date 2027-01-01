using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.Bot;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;
using SPTarkov.Server.Core.Models.Spt.Tables;
using Path = System.IO.Path;

namespace WeaponCharms;

public record Chances
{
    public double PmcEnElArma { get; init; } = 10;
    public double DeEsosEnLaPistola { get; init; } = 25;
    public double PmcEnLosBolsillos { get; init; } = 2;
    public double PmcEnLaMochila { get; init; } = 3;
    public double Chaquetas { get; init; } = 2;
    public double BolsasDeDeporte { get; init; } = 1;
    public double SueltosPorElMapa { get; init; } = 1;
    public int MaximoDeSueltos { get; init; } = 3;
}

// Los charms no se venden: los llevan los PMC y salen en chaquetas y bolsas de deporte
[Injectable(InjectionType.Singleton, 700002)]
public class Loot(ModHelper mods, LocationTable locations, TemplateTable templates, BotGeneratorHelper bots) : IOnLoad
{
    private static readonly MongoId[] Jackets =
        [new("578f8778245977358849a9b5"), new("59387ac686f77401442ddd61"), new("5914944186f774189e5e76c2"), new("67adf4a95247ac91530fcec7")];
    private static readonly MongoId[] Bags = [new("578f87a3245977356274f2cb"), new("61aa1e9a32a4743c3453d2cf")];
    // Lo que el juego deja sobre muebles, estantes y suelos y mide una casilla: joyas, casa, electronica, informacion y otros
    private static readonly HashSet<MongoId> Small =
        [new("57864a3d24597754843f8721"), new("57864c322459775490116fbf"), new("57864a66245977548f04a81f"), new("5448ecbe4bdc2d60728b4568"), new("590c745b86f7743cc433c5f2")];
    private static Loot? _me;
    private static bool _failed;
    private Chances _chances = new();

    // La primera vez escribe config.json con los valores normales. Si ya existe no lo toca: es del jugador
    private static void Prepare(string file)
    {
        if (File.Exists(file)) return;
        try
        {
            using var normal = typeof(Loot).Assembly.GetManifestResourceStream("config.json")!;
            using var made = new FileStream(file, FileMode.CreateNew);
            normal.CopyTo(made);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("[WeaponCharms] No se pudo crear config.json, se usan los valores normales: " + e.Message);
        }
    }

    public Task OnLoadAsync(CancellationToken token)
    {
        if (!Keychain.Ready) return Task.CompletedTask;
        _me = this;
        var file = Path.Combine(mods.GetAbsolutePathToModFolder(typeof(Loot).Assembly), "config.json");
        Prepare(file);
        try
        {
            if (File.Exists(file)) _chances = JsonSerializer.Deserialize<Chances>(File.ReadAllText(file), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
            }) ?? _chances;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("[WeaponCharms] config.json no se pudo leer, se usan los valores normales: " + e.Message);
        }

        var maps = 0;
        foreach (var map in locations.GetDictionary().Values)
        {
            if (map?.StaticLoot is not { } loot) continue;
            loot.AddTransformer(AddToContainers);
            maps++;
        }

        try
        {
            var target = AccessTools.Method(typeof(BotLootGenerator), nameof(BotLootGenerator.GenerateLoot))
                ?? throw new MissingMethodException(nameof(BotLootGenerator), nameof(BotLootGenerator.GenerateLoot));
            new Harmony("com.letthezoka.weaponcharms").Patch(target, postfix: new HarmonyMethod(typeof(Loot), nameof(AfterLoot)));
        }
        catch (Exception e) { Console.WriteLine("[WeaponCharms] Los PMC no llevaran charms: " + e.Message); }

        try
        {
            var target = AccessTools.Method(typeof(LocationLootGenerator), nameof(LocationLootGenerator.GenerateDynamicLoot))
                ?? throw new MissingMethodException(nameof(LocationLootGenerator), nameof(LocationLootGenerator.GenerateDynamicLoot));
            new Harmony("com.letthezoka.weaponcharms").Patch(target, postfix: new HarmonyMethod(typeof(Loot), nameof(AfterMap)));
        }
        catch (Exception e) { Console.WriteLine("[WeaponCharms] No habra charms sueltos por el mapa: " + e.Message); }

        Console.WriteLine($"[WeaponCharms] Charms en las incursiones: {maps} mapas. PMC: arma {_chances.PmcEnElArma}%, bolsillos {_chances.PmcEnLosBolsillos}%, mochila {_chances.PmcEnLaMochila}%. Sueltos {_chances.SueltosPorElMapa}%, maximo {_chances.MaximoDeSueltos}");
        return Task.CompletedTask;
    }

    private Dictionary<MongoId, StaticLootDetails>? AddToContainers(Dictionary<MongoId, StaticLootDetails>? all)
    {
        if (all == null) return all;
        foreach (var id in Jackets) Add(all, id, _chances.Chaquetas);
        foreach (var id in Bags) Add(all, id, _chances.BolsasDeDeporte);
        return all;
    }

    private static void Add(Dictionary<MongoId, StaticLootDetails> all, MongoId container, double percent)
    {
        percent = Math.Clamp(percent, 0, 90);
        if (percent <= 0 || !all.TryGetValue(container, out var details) || details?.ItemDistribution == null) return;
        var charms = Keychain.Charms.Where(c => c.Entorno > 0).ToList();
        if (charms.Count == 0) return;
        var ours = charms.Select(c => new MongoId(c.Id)).ToHashSet();
        var items = details.ItemDistribution.Where(i => !ours.Contains(i.Tpl)).ToList();
        var total = items.Sum(i => (double)(i.RelativeProbability ?? 0));
        if (total <= 0) return;
        // El porcentaje es para todos juntos, y se reparte segun la rareza de cada uno
        var part = total * percent / (100 - percent) / charms.Sum(c => c.Entorno);
        items.AddRange(charms.Select(c => new ItemDistribution { Tpl = new MongoId(c.Id), RelativeProbability = (float)(part * c.Entorno) }));
        details.ItemDistribution = items;
    }

    // Con el equipo y el botin normal ya puestos
    public static void AfterLoot(MongoId botId, BotGenerationDetails botGenerationDetails, BotBaseInventory botInventory)
    {
        if (_me == null || _failed || !botGenerationDetails.IsPmc || botGenerationDetails.IsPlayerScav) return;
        try { _me.Give(botId, botInventory); }
        catch (Exception e)
        {
            // Un fallo nuestro no puede dejar la incursion sin bots
            _failed = true;
            Console.WriteLine("[WeaponCharms] Los PMC dejan de llevar charms por un error: " + e);
        }
    }

    // Con los objetos sueltos ya elegidos: alguno pequeno se cambia por un charm, en su mismo sitio
    public static void AfterMap(LooseLoot dynamicLootDist, List<SpawnpointTemplate> __result)
    {
        if (_me == null || __result == null) return;
        try { _me.Scatter(dynamicLootDist, __result); }
        catch (Exception e) { Console.WriteLine("[WeaponCharms] No se pudieron repartir charms sueltos: " + e); }
    }

    private void Scatter(LooseLoot map, List<SpawnpointTemplate> points)
    {
        // Los puntos fijos llevan cosas de misiones: no se tocan
        var kept = (map.SpawnpointsForced ?? []).Select(p => p.Template?.Id).ToHashSet();
        var left = _chances.MaximoDeSueltos;
        foreach (var point in points.OrderBy(_ => Random.Shared.Next()))
        {
            if (left <= 0) return;
            if (!Lucky(_chances.SueltosPorElMapa) || point.IsAlwaysSpawn == true || kept.Contains(point.Id)) continue;
            var items = point.Items?.ToList();
            if (items is not { Count: 1 } || !templates.Items.TryGetValue(items[0].Template, out var old) || !Small.Contains(old.Parent)) continue;
            if (old.Properties is not { Width: 1, Height: 1 } || old.Properties.QuestItem == true) continue;
            if (Pick(c => c.Entorno) is not { } which) return;
            var charm = new Item { Id = new MongoId(), Template = which, Upd = new Upd { StackObjectsCount = 1 } }.ToLootItem();
            point.Root = charm.Id;
            point.Items = [charm];
            left--;
        }
    }

    private void Give(MongoId bot, BotBaseInventory inventory)
    {
        if (Lucky(_chances.PmcEnElArma)) OnWeapon(inventory);
        if (Lucky(_chances.PmcEnLosBolsillos)) Carry(bot, inventory, EquipmentSlots.Pockets, EquipmentSlots.TacticalVest);
        if (Lucky(_chances.PmcEnLaMochila)) Carry(bot, inventory, EquipmentSlots.Backpack);
    }

    // Uno al azar segun su rareza; ninguno si todos estan a 0
    private static MongoId? Pick(Func<Charm, double> tickets) =>
        Catalog.Pick(Keychain.Charms, tickets, Random.Shared.NextDouble()) is { } charm ? new MongoId(charm.Id) : default(MongoId?);

    private static bool Lucky(double percent) => Random.Shared.NextDouble() * 100 < percent;

    private void OnWeapon(BotBaseInventory inventory)
    {
        if (inventory.Items is not { } items) return;
        // Si la elegida no lleva o no admite soporte, se prueba con las demas
        string[] order = [nameof(EquipmentSlots.FirstPrimaryWeapon), nameof(EquipmentSlots.SecondPrimaryWeapon), nameof(EquipmentSlots.Holster)];
        if (Lucky(_chances.DeEsosEnLaPistola)) order = [order[2], order[0], order[1]];
        foreach (var slot in order)
        {
            var weapon = items.FirstOrDefault(i => i.SlotId == slot);
            if (weapon == null || !templates.Items.TryGetValue(weapon.Template, out var template)) continue;
            if (template.Properties?.Slots?.Any(s => s.Name == Keychain.MountSlot) != true) continue;
            if (items.Any(i => i.ParentId == weapon.Id.ToString() && i.SlotId == Keychain.MountSlot)) return;
            if (Pick(c => c.Pmc) is not { } which) return;
            var mount = new Item { Id = new MongoId(), Template = Keychain.MountId, ParentId = weapon.Id, SlotId = Keychain.MountSlot };
            items.Add(mount);
            items.Add(new Item { Id = new MongoId(), Template = which, ParentId = mount.Id.ToString(), SlotId = Keychain.CharmSlot });
            return;
        }
    }

    // Va al primero que tenga hueco; si no hay ninguno, ese PMC se queda sin el
    private void Carry(MongoId bot, BotBaseInventory inventory, params EquipmentSlots[] where)
    {
        if (Pick(c => c.Pmc) is not { } which) return;
        var charm = new Item { Id = new MongoId(), Template = which };
        bots.AddItemWithChildrenToEquipmentSlot(bot, [.. where], charm.Id, charm.Template, [charm], inventory);
    }
}
