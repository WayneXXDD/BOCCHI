using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
namespace BOCCHI.Modules.Carrots.Upstream43;

public enum ZoneId : ushort
{
    Unknown = 0,

    SouthHorn = 1252,

    NorthHorn = 1346,
}

public static class ZoneIdExtensions
{
    public static string TreasureDataFolder(this ZoneId zoneId) => zoneId switch
    {
        ZoneId.SouthHorn => "SouthHorn",
        ZoneId.NorthHorn => "NorthHorn",
        var _ => throw new NotSupportedException($"No treasure data folder for zone {zoneId}")
    };
}
