using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class ItemsControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;
    private static string? _accessToken;

    public ItemsControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetItems_FolderView_ReturnsAlbumDirectoriesAndLooseTracks()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var manager = _factory.Services.GetRequiredService<ILibraryManager>();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var album = new MusicAlbum { Name = "Album", Path = path, Id = Guid.NewGuid() };
        manager.CreateItem(album, null);
        var disc = new Folder { Name = "Disc 1", Path = Path.Combine(path, "Disc 1") };
        var track = new Audio { Name = "Track", Path = Path.Combine(disc.Path, "Track.mp3") };
        var loose = new Audio { Name = "Loose", Path = Path.Combine(path, "Loose.mp3") };
        album.AddChild(disc);
        disc.AddChild(track);
        album.AddChild(loose);

        var url = $"Items?parentId={album.Id}&sortBy=SortName";
        var token = TestContext.Current.CancellationToken;
        var normal = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url, _jsonOptions, token);
        Assert.NotNull(normal);
        Assert.Collection(normal.Items, i => Assert.Equal(loose.Id, i.Id), i => Assert.Equal(track.Id, i.Id));

        var folders = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&folderView=true", _jsonOptions, token);
        Assert.NotNull(folders);
        Assert.Collection(folders.Items, i => Assert.Equal(disc.Id, i.Id), i => Assert.Equal(loose.Id, i.Id));

        var page = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&folderView=true&limit=1", _jsonOptions, token);
        Assert.NotNull(page);
        Assert.Equal(2, page.TotalRecordCount);
        Assert.Equal(disc.Id, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task GetItems_FolderView_FiltersAndPagesByDirectoryName()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var folder = new Folder { Name = "Classical", Path = path, Id = Guid.NewGuid() };
        _factory.Services.GetRequiredService<ILibraryManager>().CreateItem(folder, null);
        var album = new MusicAlbum { Name = "Symphonies", Path = Path.Combine(path, "Ludwig van Beethoven") };
        folder.AddChild(album);
        folder.AddChild(new Folder { Name = "Mozart", Path = Path.Combine(path, "Mozart") });

        var url = $"Items?parentId={folder.Id}&sortBy=SortName&limit=1";
        var token = TestContext.Current.CancellationToken;
        var page = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&folderView=true", _jsonOptions, token);
        Assert.NotNull(page);
        Assert.Equal(album.Id, Assert.Single(page.Items).Id);

        var filtered = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&folderView=true&nameStartsWith=L", _jsonOptions, token);
        Assert.NotNull(filtered);
        Assert.Equal(album.Id, Assert.Single(filtered.Items).Id);

        var normal = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&nameStartsWith=S", _jsonOptions, token);
        Assert.NotNull(normal);
        Assert.Equal("Symphonies", Assert.Single(normal.Items).Name);
    }

    [Fact]
    public async Task GetItems_FolderView_KeepsMoviesInTheirDirectory()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var folder = new Folder { Name = "Movies", Path = path, Id = Guid.NewGuid() };
        _factory.Services.GetRequiredService<ILibraryManager>().CreateItem(folder, null);
        var movie = new Movie { Name = "Movie", Path = Path.Combine(path, "Movie.mkv") };
        folder.AddChild(movie);
        var collection = await _factory.Services.GetRequiredService<ICollectionManager>().CreateCollectionAsync(
            new CollectionCreationOptions { Name = "Collection", ItemIdList = [movie.Id.ToString("N")] });

        var config = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        var original = config.EnableGroupingMoviesIntoCollections;
        try
        {
            config.EnableGroupingMoviesIntoCollections = true;
            var url = $"Items?parentId={folder.Id}";
            var token = TestContext.Current.CancellationToken;
            var normal = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url, _jsonOptions, token);
            Assert.NotNull(normal);
            Assert.Equal(collection.Id, Assert.Single(normal.Items).Id);

            var folders = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(url + "&folderView=true", _jsonOptions, token);
            Assert.NotNull(folders);
            Assert.Equal(movie.Id, Assert.Single(folders.Items).Id);
        }
        finally
        {
            config.EnableGroupingMoviesIntoCollections = original;
        }
    }

    [Fact]
    public async Task GetItems_NoApiKeyOrUserId_Success()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var response = await client.GetAsync("Items", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Users/{0}/Items")]
    [InlineData("Users/{0}/Items/Resume")]
    public async Task GetUserItems_NonexistentUserId_NotFound(string format)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, format, Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("Items?userId={0}")]
    [InlineData("Users/{0}/Items")]
    [InlineData("Users/{0}/Items/Resume")]
    public async Task GetItems_UserId_Ok(string format)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var userDto = await AuthHelper.GetUserDtoAsync(client);

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, format, userDto.Id), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = await response.Content.ReadFromJsonAsync<QueryResult<BaseItemDto>>(_jsonOptions, TestContext.Current.CancellationToken);
        Assert.NotNull(items);
    }
}
