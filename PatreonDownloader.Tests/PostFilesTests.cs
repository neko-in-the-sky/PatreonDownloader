using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PatreonDownloader.Implementation;
using PatreonDownloader.Implementation.Models;
using UniversalDownloaderPlatform.Common.Enums;
using UniversalDownloaderPlatform.Common.Events;
using UniversalDownloaderPlatform.Common.Interfaces;
using UniversalDownloaderPlatform.Common.Interfaces.Models;
using Xunit;

namespace PatreonDownloader.Tests
{
    public sealed class PostFilesTests : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("PatreonDownloaderTests").FullName;

        public void Dispose() => Directory.Delete(_directory, true);

        [Fact]
        public async Task Crawl_NewPost_FileContainsPostAndOnlyItsIncludedEntries()
        {
            await Crawl(Page(Post("5"), Post("4")));

            JObject file = JObject.Parse(Read("5_post.json"));
            Assert.Equal("Title 5", (string)file["data"]["attributes"]["title"]);
            Assert.Equal(new[] { "m5" }, file["included"].Select(x => (string)x["id"]));
            Assert.Contains("\"2026-12-01T10:00:00.000+00:00\"", Read("5_post.json"));
            Assert.Equal(new[] { "4_post.json", "5_post.json" }, Files());
        }

        [Theory]
        [InlineData(FileExistsAction.BackupIfDifferent)]
        [InlineData(FileExistsAction.ReplaceIfDifferent)]
        public async Task Crawl_OnlyLikesAndLinksChanged_ExistingFilesAreKept(FileExistsAction action)
        {
            await Crawl(Page(Post("5", likes: 1, token: "aaa")), action, all: true);
            string post = Read("5_post.json"), description = Read("5_description.json");

            await Crawl(Page(Post("5", likes: 2, token: "bbb")), action, all: true);

            Assert.Equal(post, Read("5_post.json"));
            Assert.Equal(description, Read("5_description.json"));
            Assert.Equal(new[] { "5_description.json", "5_embed.txt", "5_post.json" }, Files());
        }

        [Theory]
        [InlineData("title")]
        [InlineData("text")]
        [InlineData("embed")]
        [InlineData("media")]
        public async Task Crawl_PostEdited_OldVersionIsBackedUp(string change)
        {
            await Crawl(Page(Post("5")));
            string original = Read("5_post.json");

            await Crawl(Page(change switch
            {
                "title" => Post("5", title: "New"),
                "text" => Post("5", text: "New"),
                "embed" => Post("5", embed: "New"),
                _ => Post("5", media: "new")
            }));

            Assert.NotEqual(original, Read("5_post.json"));
            string backup = Assert.Single(Files(), x => x.StartsWith("5_post_old_"));
            Assert.Equal(original, Read(backup));
        }

        [Fact]
        public async Task Crawl_PostEdited_DescriptionAndEmbedAreBackedUp()
        {
            await Crawl(Page(Post("5")), all: true);
            await Crawl(Page(Post("5", text: "New", embed: "New")), all: true);

            Assert.Contains("Text 5", Read(Assert.Single(Files(), x => x.StartsWith("5_description_old_"))));
            Assert.Contains("Embed 5", Read(Assert.Single(Files(), x => x.StartsWith("5_embed_old_"))));
            Assert.Contains("New", Read("5_description.json"));
            Assert.Contains("New", Read("5_embed.txt"));
        }

        [Theory]
        [InlineData(FileExistsAction.KeepExisting, "Title 5")]
        [InlineData(FileExistsAction.ReplaceIfDifferent, "New")]
        [InlineData(FileExistsAction.AlwaysReplace, "New")]
        public async Task Crawl_PostEdited_FileExistsActionIsObeyed(FileExistsAction action, string expectedTitle)
        {
            await Crawl(Page(Post("5")), action);
            await Crawl(Page(Post("5", title: "New")), action);

            Assert.Equal(expectedTitle, Title("5_post.json"));
            Assert.Equal(new[] { "5_post.json" }, Files());
        }

        [Fact]
        public async Task Crawl_PostHiddenOrDeleted_FilesAreNotTouched()
        {
            await Crawl(Page(Post("5"), Post("4")), all: true);
            string[] files = Files();
            string hidden = Read("5_post.json"), deleted = Read("4_post.json");

            await Crawl(Page(Post("5", title: "Hidden", canView: false)), FileExistsAction.AlwaysReplace, all: true);

            Assert.Equal(files, Files());
            Assert.Equal(hidden, Read("5_post.json"));
            Assert.Equal(deleted, Read("4_post.json"));
        }

        [Fact]
        public async Task Crawl_SavedPagesExist_PostFilesAreCreatedBeforePagesAreOverwritten()
        {
            Write("page_1.json", Page(Post("5"), Post("3", canView: false)));
            Write("page_2.json", Page(Post("4")));

            //post 4 was deleted, post 5 was edited
            await Crawl(Page(Post("5", title: "New")), json: true);

            Assert.Equal("Title 4", Title("4_post.json"));
            Assert.Equal("New", Title("5_post.json"));
            Assert.Equal("Title 5", Title(Assert.Single(Files(), x => x.StartsWith("5_post_old_"))));
            Assert.DoesNotContain("3_post.json", Files());
            Assert.Contains("New", Read("page_1.json"));
        }

        [Fact]
        public async Task Crawl_SavedPagesExist_UserIsNotified()
        {
            Write("page_1.json", Page(Post("5"), Post("4")));
            Write("page_2.json", "damaged");

            List<CrawlerMessageEventArgs> messages = await Crawl(Page(Post("5", title: "New")));

            Assert.Contains(messages, x => x.MessageType == CrawlerMessageType.Info && x.Message == "Created 2 post files from previously saved pages");
            Assert.Contains(messages, x => x.MessageType == CrawlerMessageType.Error && x.Message.Contains("page_2.json"));
            Assert.Contains(messages, x => x.MessageType == CrawlerMessageType.Warning && x.Message.Contains("5_post_old_"));
        }

        [Fact]
        public async Task CreatePostFiles_SeveralVersionsAndDamagedPage_NewestVersionIsUsedAndExistingFilesAreKept()
        {
            Write("page_1.json", Page(Post("5", title: "Newest"), Post("4")));
            Write("page_2.json", Page(Post("5", title: "Older"), Post("2")));
            Write("page_3.json", "damaged");
            Write("page_1_copy.json", Page(Post("1")));
            Write("4_post.json", "existing");
            File.SetLastWriteTimeUtc(Path.Combine(_directory, "page_2.json"), DateTime.UtcNow.AddDays(-1));

            int errors = 0;
            int count = await SavedPagesHelper.CreatePostFiles(Settings(FileExistsAction.AlwaysReplace, false, false, false),
                (level, _, _) => errors += level == LogMessageLevel.Error ? 1 : 0);

            Assert.Equal(2, count);
            Assert.Equal(1, errors);
            Assert.Equal("Newest", Title("5_post.json"));
            Assert.Equal("Title 2", Title("2_post.json"));
            Assert.Equal("existing", Read("4_post.json"));
            Assert.DoesNotContain("1_post.json", Files());
        }

        [Fact]
        public async Task Crawl_SubDirectoriesAreUsed_FilesAreSavedIntoPostDirectory()
        {
            Write("page_1.json", Page(Post("4")));

            await Crawl(Page(Post("5")), all: true, subDirectories: true);

            Assert.Equal(new[] { "description.json", "embed.txt", "post.json" },
                Directory.GetFiles(Assert.Single(Directory.GetDirectories(_directory, "[5]*")))
                    .Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));
            Assert.True(File.Exists(Path.Combine(Assert.Single(Directory.GetDirectories(_directory, "[4]*")), "post.json")));
        }

        private async Task<List<CrawlerMessageEventArgs>> Crawl(string page, FileExistsAction action = FileExistsAction.BackupIfDifferent,
            bool all = false, bool json = false, bool subDirectories = false)
        {
            PatreonPageCrawler crawler = new PatreonPageCrawler(new FakeWebDownloader(page), new FakePluginManager());
            await crawler.BeforeStart(Settings(action, all, json, subDirectories));
            List<CrawlerMessageEventArgs> messages = new List<CrawlerMessageEventArgs>();
            crawler.CrawlerMessage += (_, e) => messages.Add(e);
            await crawler.Crawl(new PatreonCrawlTargetInfo { Id = 1, Name = "Test" });
            return messages;
        }

        private PatreonDownloaderSettings Settings(FileExistsAction action, bool all, bool json, bool subDirectories) =>
            new PatreonDownloaderSettings
            {
                DownloadDirectory = _directory,
                FileExistsAction = action,
                SavePosts = true,
                SaveDescriptions = all,
                SaveEmbeds = all,
                SaveJson = json,
                SaveAvatarAndCover = false,
                IsUseSubDirectories = subDirectories
            };

        private static string Page(params JObject[] posts) => new JObject
        {
            ["data"] = new JArray(posts.Select(x => x["post"])),
            ["included"] = new JArray(posts.Select(x => x["media"]))
        }.ToString();

        private static JObject Post(string id, string title = null, string text = null, string embed = null,
            string media = null, int likes = 0, string token = "aaa", bool canView = true)
        {
            string mediaId = media ?? $"m{id}";
            string inlineImage = $"https://c10.patreonusercontent.com/4/patreon-media/p/post/{id}/1.png?token-time={token}&token-hash={token}";
            return new JObject
            {
                ["post"] = new JObject
                {
                    ["id"] = id,
                    ["type"] = "post",
                    ["attributes"] = new JObject
                    {
                        ["title"] = title ?? $"Title {id}",
                        ["content_json_string"] = new JObject { ["text"] = text ?? $"Text {id}", ["src"] = inlineImage }.ToString(),
                        ["current_user_can_view"] = canView,
                        ["like_count"] = likes,
                        ["published_at"] = "2026-12-01T10:00:00.000+00:00",
                        ["embed"] = new JObject { ["subject"] = embed ?? $"Embed {id}", ["url"] = "https://example.com" },
                        ["post_file"] = new JObject { ["name"] = "file.png", ["url"] = inlineImage }
                    },
                    ["relationships"] = new JObject
                    {
                        ["images"] = new JObject { ["data"] = new JArray(new JObject { ["id"] = mediaId, ["type"] = "media" }) },
                        ["poll"] = new JObject { ["data"] = null }
                    }
                },
                ["media"] = new JObject
                {
                    ["id"] = mediaId,
                    ["type"] = "media",
                    ["attributes"] = new JObject
                    {
                        ["file_name"] = $"https://www.patreon.com/media-u/{token}",
                        ["download_url"] = $"https://www.patreon.com/media-u/{token}"
                    }
                }
            };
        }

        private sealed class FakeWebDownloader : IWebDownloader
        {
            private readonly string _page;
            public FakeWebDownloader(string page) => _page = page;
            public Task BeforeStart(IUniversalDownloaderPlatformSettings settings) => Task.CompletedTask;
            public void UpdateCookies(CookieCollection cookieCollection) { }
            public Task DownloadFile(string url, string path, string refererUrl = null) => throw new NotSupportedException();
            public Task<string> DownloadString(string url, string refererUrl = null) => Task.FromResult(_page);
        }

        private sealed class FakePluginManager : IPluginManager
        {
            public Task BeforeStart(IUniversalDownloaderPlatformSettings settings) => Task.CompletedTask;
            public Task DownloadCrawledUrl(ICrawledUrl crawledUrl) => throw new NotSupportedException();
            public Task<List<string>> ExtractSupportedUrls(string htmlContents) => throw new NotSupportedException();
            public Task ProcessCrawledUrl(ICrawledUrl crawledUrl) => throw new NotSupportedException();
        }

        private string[] Files() => Directory.GetFiles(_directory).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        private string Read(string name) => File.ReadAllText(Path.Combine(_directory, name));
        private void Write(string name, string contents) => File.WriteAllText(Path.Combine(_directory, name), contents);
        private string Title(string name) => (string)JObject.Parse(Read(name))["data"]["attributes"]["title"];
    }
}
