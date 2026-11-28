using System.Collections.Generic;
using System.Numerics;
namespace BOCCHI.Modules.Carrots.Upstream43;

public static class NorthHornData
{
    private static readonly AethernetData BaseCamp = new()
    {
        Id = 5571,
        BaseId = 2015429,
        Position = new(880.002f, 259.74f, 880.059f),
        Destination = new(882.18f, 258.5f, 882.263f),
        DeadRadius = 3.34f
    };

    private static readonly AethernetData TheCrownOfKarnak = new()
    {
        Id = 5576,
        BaseId = 2015434,
        Position = new(451.684f, 70.927f, 528.839f),
        Destination = new(453.897f, 70f, 530.314f),
        DeadRadius = 3f
    };

    private static readonly AethernetData SinkingSanctuary = new()
    {
        Id = 5572,
        BaseId = 2015430,
        Position = new(357.669f, 45.766f, -554.308f),
        Destination = new(357.311f, 45.094f, -556.975f),
        DeadRadius = 3f
    };

    private static readonly AethernetData SuspendedMasonry = new()
    {
        Id = 5573,
        BaseId = 2015431,
        Position = new(-547.247f, 67.998f, 594.404f),
        Destination = new(-549.244f, 67.178f, 596.183f),
        DeadRadius = 3f
    };

    private static readonly AethernetData MolderingOutskirts = new()
    {
        Id = 5574,
        BaseId = 2015432,
        Position = new(-388.573f, 41.221f, -440.52f),
        Destination = new(-386.639f, 39.293f, -438.26f),
        DeadRadius = 3.55f
    };

    private static readonly AethernetData UnhallowedHamlet = new()
    {
        Id = 5575,
        BaseId = 2015433,
        Position = new(-13.364f, 3.145f, -40.512f),
        Destination = new(-15.738f, 2.065f, -44.486f),
        DeadRadius = 4.75f
    };


    public static readonly AethernetData[] Aetherytes =
    [BaseCamp, TheCrownOfKarnak, SinkingSanctuary, SuspendedMasonry, MolderingOutskirts, UnhallowedHamlet];

    public static readonly CarrotData[] Pads =
    [
        // Keep in sync with BOCCHI.Treasure/Data/NorthHorn/carrot_locations.json (worker-accepted).
        new(1, new(-258.7481f, 3.588304f, 53.59217f), 40),
        new(2, new(-254f, 54.388798f, -739f), 27),
        new(3, new(-580.706f, 160.923f, 794.941f), 41),
        new(4, new(287.2872f, 142.99992f, -366.9024f), 26),
        new(5, new(756.858f, 68.92707f, -79.33746f), 24),
        new(6, new(-847.9f, 114f, 196.6f), 34),
        new(7, new(-560.9f, 50.74249f, -447f), 37),
        new(8, new(625.8f, 61.06923f, -846.3f), 43),
        new(9, new(7.60699f, 4.3169565f, -35.67316f), 39),
        new(10, new(-608.8f, 59.286507f, 373.9f), 34),
        new(11, new(-857.4f, 71.45287f, 379.6f), 34),
        new(12, new(226f, 90.400055f, 904f), 30),
        new(13, new(-814.6948f, 5.6813054f, -561.0853f), 45),
        new(14, new(-500f, 48.000004f, -867.6f), 38),
        new(15, new(108f, 22.332209f, -556f), 25),
        new(16, new(-808f, 6.3495464f, -879f), 46),
        new(17, new(960f, 97.05797f, -879f), 44),
        new(18, new(-124f, 76.75548f, 777f), 30),
        new(19, new(-35f, 72.89336f, -860f), 27),
        new(20, new(-604f, 160.05638f, 939.1f), 41),
        new(21, new(882.1526f, 53.999996f, 115.9092f), 20),
        new(22, new(923f, 80.26997f, -277f), 28),
        new(23, new(-129.7795f, 8.029996f, -171.18f), 39),
        new(24, new(853.9f, 70.20017f, -343.3f), 28),
        new(25, new(-956.1f, 157.8f, 720.2f), 42),
    ];

}
