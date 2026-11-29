using System.Text.Json;

namespace TruckRadio.Data;

/// <summary>User-approved radius scale for added cities, not real transmitter coverage.</summary>
public static class PopulationRadius
{
    public static double CityMultiplier(long? population)=>population switch {
        >=0 and <5000=>0,
        >=5000 and <20000=>0.5,
        >=20000 and <100000=>0.7,
        >=100000 and <500000=>0.8,
        >=500000 and <1000000=>1,
        >=1000000 and <=5000000=>1.3,
        >5000000=>1.6,
        _=>1
    };
    internal static double ReadAndValidate(JsonElement city)
    {
        long? population=city.TryGetProperty("population",out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var count)?count:null;
        double radius=LegacyCityMultiplier(population);
        JsonContract.Require(city.GetProperty("relativeRadius").GetDouble()==radius&&city.GetProperty("relativeWhitenoise").GetDouble()==1);
        return radius;
    }
    // The old packaged overlays include an explicit radius calculated with their original scale.
    internal static double LegacyCityMultiplier(long? population)=>population switch {
        >=0 and <5000=>0,
        >=5000 and <20000=>0.5,
        >=20000 and <100000=>0.8,
        >=100000 and <500000=>1,
        >=500000 and <1000000=>1.3,
        >=1000000 and <=5000000=>1.6,
        >5000000=>2,
        _=>1
    };
}
