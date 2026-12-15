using System.IO;
using System.Linq;
using Jellyfin.Plugin.VOT;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class TranslationManagementPageTests
{
    [Test]
    public async Task GetPages_PrefersSettingsForPluginSettingsAndAddsManagementMenuEntry()
    {
        var plugin = new Plugin(Substitute.For<IApplicationPaths>(), Substitute.For<IXmlSerializer>());
        var pages = plugin.GetPages().ToArray();
        var settingsPage = pages[0];
        var managementPage = pages.Single(candidate => candidate.Name == "VOT - Переводы");

        await Assert.That(settingsPage.Name).IsEqualTo("VOT");
        await Assert.That(settingsPage.EnableInMainMenu).IsTrue();
        await Assert.That(settingsPage.DisplayName).IsEqualTo("VOT. Настройки");
        await Assert.That(managementPage.EnableInMainMenu).IsTrue();
        await Assert.That(managementPage.DisplayName).IsEqualTo("VOT. Переводы");
        await Assert.That(managementPage.MenuIcon).IsEqualTo("translate");
    }

    [Test]
    public async Task EmbeddedPage_ContainsStateActionsAndStopsPollingOnPageHide()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(
            "Jellyfin.Plugin.VOT.Configuration.translationManagementPage.html")
            ?? throw new InvalidOperationException("The translation management page resource was not embedded.");
        using var reader = new StreamReader(stream);
        var page = await reader.ReadToEndAsync();

        await Assert.That(page.Contains("candidate.State === 'Queued' || candidate.State === 'Processing'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("label: 'Отменить'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("candidate.State === 'Failed'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("label: 'Повторить'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("candidate.State === 'Cancelled' ? 'Перевести повторно' : 'Перевести'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("addEventListener('pagehide'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("clearInterval(VotManagement.timer)", StringComparison.Ordinal)).IsTrue();
    }
}
