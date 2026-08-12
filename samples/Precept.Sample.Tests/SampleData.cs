namespace Precept.Sample.Tests;

/// <summary>
/// The shapes the sample's <c>testdata.json</c> binds onto. Nothing here is framework code — a
/// suite writes classes for its own domain, and the set each one reads from follows its name:
/// <c>TestUser</c> reads <c>users</c>, <c>Client</c> reads <c>clients</c>, <c>Vehicle</c> reads
/// <c>vehicles</c>.
/// </summary>
public sealed class TestUser
{
    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

/// <summary>A customer, created through the API by the factory registered in <see cref="SampleStartup"/>.</summary>
public sealed class Client
{
    /// <summary>Assigned by the service on creation, which is why the factory returns what it posted.</summary>
    public string? Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;
}

/// <summary>Shows dynamic values that are not merely unique: a generated VIN, plate and date.</summary>
public sealed class Vehicle
{
    public string Vin { get; set; } = string.Empty;

    public string Plate { get; set; } = string.Empty;

    public int Year { get; set; }

    public DateOnly RegisteredOn { get; set; }
}
