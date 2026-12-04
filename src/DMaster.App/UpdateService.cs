using System.Reflection;
using DMaster.Core;

namespace DMaster.App;

/// <summary>版本信息与更新清单地址的小工具。</summary>
public static class UpdateService
{
    public static Version CurrentVersion
        => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);

    public static string VersionText => "v" + CurrentVersion.ToString(3);

    public static string FeedUrl(AppSettings settings)
        => string.IsNullOrWhiteSpace(settings.UpdateFeedUrl)
            ? AppSettings.DefaultUpdateFeed
            : settings.UpdateFeedUrl.Trim();
}
