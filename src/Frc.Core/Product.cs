namespace HackNyang.Frc;

public static class Product
{
    public const string Name = "복구냥", EnglishName = "HackNyang File Recovery Center", WorkRoot = "복구냥 작업", ResultRoot = "복구냥 복구 결과";
    public static string Version { get; } = typeof(Product).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
