using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using PatreonDownloader.Implementation.Models;
using PatreonDownloader.Implementation.Models.JSONObjects.Posts;
using UniversalDownloaderPlatform.Common.Enums;

namespace PatreonDownloader.Implementation
{
    /// <summary>
    /// Helper used to create post files from the page_#.json files saved by previous runs
    /// </summary>
    internal static class SavedPagesHelper
    {
        private static readonly Regex _pageFileRegex = new Regex(@"^page_[0-9]+\.json$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Create post files for all posts in the saved pages which do not have them yet. Existing files are never changed.
        /// </summary>
        /// <param name="settings">Settings</param>
        /// <param name="loggingFunction">Logging function</param>
        /// <returns>Number of created files</returns>
        public static async Task<int> CreatePostFiles(PatreonDownloaderSettings settings, Action<LogMessageLevel, string, Exception> loggingFunction)
        {
            //Pages can be left from different runs, the most recent version of the post should be used
            List<FileInfo> pages = new DirectoryInfo(settings.DownloadDirectory).GetFiles("page_*.json")
                .Where(x => _pageFileRegex.IsMatch(x.Name))
                .OrderByDescending(x => x.LastWriteTimeUtc)
                .ToList();

            int createdCount = 0;
            foreach (FileInfo page in pages)
            {
                try
                {
                    string json = await File.ReadAllTextAsync(page.FullName);
                    Root jsonRoot = JsonConvert.DeserializeObject<Root>(json);
                    PostDataPage postDataPage = new PostDataPage(json);

                    foreach (RootData post in jsonRoot.Data.Where(x => x.Type == "post" && x.Attributes.CurrentUserCanView))
                    {
                        PatreonCrawledUrl entry = new PatreonCrawledUrl
                        {
                            PostId = post.Id,
                            Title = post.Attributes.Title,
                            PublishedAt = post.Attributes.PublishedAt
                        };

                        if (await AdditionalFileHelper.Save(AdditionalFileHelper.GetPath(settings, entry, "post.json"),
                                postDataPage.GetPostJson(post.Id), FileExistsAction.KeepExisting, loggingFunction))
                            createdCount++;
                    }
                }
                catch (Exception ex)
                {
                    loggingFunction(LogMessageLevel.Error, $"Unable to create post files from {page.Name}: {ex}", ex);
                }
            }

            return createdCount;
        }
    }
}
