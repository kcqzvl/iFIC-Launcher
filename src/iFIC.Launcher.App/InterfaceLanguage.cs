using System.Globalization;

namespace iFIC.Launcher.App;

internal sealed record InterfaceLanguage(string Code, string Name, CultureInfo Culture)
{
    private static readonly InterfaceLanguage SimplifiedChinese = new("zh-CN", "简体中文", CultureInfo.GetCultureInfo("zh-CN"));
    private static readonly InterfaceLanguage English = new("en", "English", CultureInfo.GetCultureInfo("en-US"));

    internal static IReadOnlyList<InterfaceLanguage> Options { get; } = [SimplifiedChinese, English];

    internal static InterfaceLanguage FromCode(string? code) =>
        string.Equals(code?.Trim(), English.Code, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(code?.Trim(), English.Culture.Name, StringComparison.OrdinalIgnoreCase) ? English : SimplifiedChinese;

    internal string Translate(string chinese, string english) => this == English ? english : chinese;

    public override string ToString() => Name;
}
