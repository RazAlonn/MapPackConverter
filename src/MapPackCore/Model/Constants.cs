namespace MapPackCore;

/// <summary>Safety and format limits shared across map-pack readers and writers.</summary>
public static class Constants
{
    public const int MaxAxisPoints = 4096;
    public const int MaxRecords = 65_536;
    public const int MaxXdfBytes = 128 * 1024 * 1024;
}
