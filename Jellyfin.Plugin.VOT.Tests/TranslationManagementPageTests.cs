using System.IO;
using System.Linq;
using Jellyfin.Plugin.VOT;
using Jellyfin.Plugin.VOT.Configuration;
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

        await Assert.That(settingsPage.Name).IsEqualTo("Yandex VOT (Voice Over Translation)");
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

        await Assert.That(page.Contains("type: 'All'", StringComparison.Ordinal)).IsTrue();
        var bodyStart = page.IndexOf("<body>", StringComparison.Ordinal);
        await Assert.That(bodyStart).IsGreaterThanOrEqualTo(0);
        var body = page[bodyStart..];
        await Assert.That(body.Contains("<h2>Задания и история</h2>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("job.State === 'Queued' || job.State === 'Processing' || job.State === 'Completed'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("id=\"JobBulkActions\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("id=\"ClearJobSelection\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("appendActionButton('Отменить', cancellableJobs, 'cancel')", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("appendActionButton('Удалить', completedJobs, 'delete'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("function runJobBulkAction(jobs, action)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("checkbox.dataset.jobId = job.Id", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("window.confirm(confirmMessage)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("data-field=\"action\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("api(isCompleted ? 'DELETE' : 'POST'", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("Удалить выполненное задание из истории?", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("<h2>Кандидаты на перевод</h2>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.IndexOf("id=\"Jobs\"", StringComparison.Ordinal)).IsLessThan(body.IndexOf("id=\"Candidates\"", StringComparison.Ordinal));
        await Assert.That(body.Contains("id=\"Candidates\" style=\"width: 100%; overflow-x: auto\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("return api('GET', 'Jobs')", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("candidatesApi(VotManagement.page, Boolean(forceRefresh))", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("api(refresh ? 'POST' : 'GET'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("loadLibraries().then(function () { loadCandidates(false); });", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("function updateCandidate(itemId)", StringComparison.Ordinal)).IsTrue();
        var emptyCandidatesBranch = body.IndexOf("if (!hasRows)", StringComparison.Ordinal);
        await Assert.That(emptyCandidatesBranch).IsGreaterThanOrEqualTo(0);
        var emptyCandidatesCleanup = body.IndexOf("box.replaceChildren();", emptyCandidatesBranch, StringComparison.Ordinal);
        await Assert.That(emptyCandidatesCleanup).IsGreaterThanOrEqualTo(emptyCandidatesBranch);
        await Assert.That(body.Contains("}, 10 * 1000);", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<template id=\"JobsTableTemplate\">", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<template id=\"JobRowTemplate\">", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<template id=\"CandidatesTableTemplate\">", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<template id=\"CandidateRowTemplate\">", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("#JobsTableTemplate').content.firstElementChild.cloneNode(true)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("#JobRowTemplate').content.firstElementChild.cloneNode(true)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("#CandidatesTableTemplate').content.firstElementChild.cloneNode(true)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("#CandidateRowTemplate').content.firstElementChild.cloneNode(true)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("document.createElement('table')", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("candidate.State === 'Queued' || candidate.State === 'Processing'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("label: 'Отменить'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("candidate.State === 'Failed'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("label: 'Повторить'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("key === 'retry'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("appendActionButton({ key: 'delete', label: 'Удалить' }, group.candidates)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.IndexOf("appendActionButton(group.action, group.candidates)", StringComparison.Ordinal)).IsLessThan(page.IndexOf("appendActionButton({ key: 'delete', label: 'Удалить' }, group.candidates)", StringComparison.Ordinal));
        await Assert.That(page.Contains("action.key === 'delete'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("method: 'DELETE'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("window.confirm('Удалить выбранные ошибочные задания?')", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("label: 'Перевести'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("hasSelection()", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("if (hasSelection())", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("<label><input data-field=\"selection\" type=\"checkbox\" />", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("checkbox.className = 'emby-checkbox'", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("row.querySelector('[data-field=\"selection\"]')", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("style=\"display: none\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("id=\"BulkActionBar\" style=\"display: flex;", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.IndexOf("id=\"BulkActions\"", StringComparison.Ordinal)).IsLessThan(page.IndexOf("id=\"ClearSelection\"", StringComparison.Ordinal));
        await Assert.That(page.Contains("id=\"CandidatesPager\" style=\"display: none\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("#CandidatesPager').style.display = pages > 1 ? '' : 'none'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("style.display = hasSelection() ? '' : 'none'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("MovieCandidates", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("EpisodeCandidates", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("row.insertCell().appendChild(button)", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("addEventListener('pagehide'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("clearInterval(VotManagement.jobsTimer)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("candidatesTimer", StringComparison.Ordinal)).IsFalse();
        await Assert.That(page.Contains("loadCandidates(true)", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ConfigPage_ExposesStorageSelectionAndYandexDeviceAuthorization()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(
            "Jellyfin.Plugin.VOT.Configuration.configPage.html")
            ?? throw new InvalidOperationException("The plugin configuration page resource was not embedded.");
        using var reader = new StreamReader(stream);
        var page = await reader.ReadToEndAsync();

        await Assert.That(page.Contains("id=\"TemporaryStorageProvider\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("value=\"GoogleDrive\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("value=\"YandexDisk\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("VOT/YandexDisk/", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("id=\"ConnectYandexDisk\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(page.Contains("id=\"YandexDeviceCode\"", StringComparison.Ordinal)).IsTrue();

        await Assert.That(new PluginConfiguration().TemporaryStorageProvider).IsEqualTo("GoogleDrive");
    }
}
