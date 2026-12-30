using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PatreonDownloader.Implementation.Models;
using UniversalDownloaderPlatform.Common.Enums;
using UniversalDownloaderPlatform.Common.Helpers;

namespace PatreonDownloader.Implementation
{
    /// <summary>
    /// Helper used to save text files generated from the post data (posts, descriptions, embeds)
    /// </summary>
    internal static class AdditionalFileHelper
    {
        //Patreon signs links to its files, so the same link is different in every response
        private static readonly Regex _signedQueryRegex = new Regex(
            @"(https?://[^\s""'<>\\?]*patreonusercontent\.com/[^\s""'<>\\?]*)\?[^\s""'<>]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _signedPathRegex = new Regex(
            @"(https?://www\.patreon\.com/media-u/)[^\s""'<>\\]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Get full path to the additional file of the post
        /// </summary>
        /// <param name="settings">Settings</param>
        /// <param name="post">Crawled url with published date, post title and post id</param>
        /// <param name="filename">Name of the file, will be prefixed with post id if subdirectories are not used</param>
        /// <returns></returns>
        public static string GetPath(PatreonDownloaderSettings settings, PatreonCrawledUrl post, string filename)
        {
            if (!settings.IsUseSubDirectories)
                return Path.Combine(settings.DownloadDirectory, $"{post.PostId}_{filename}");

            return Path.Combine(settings.DownloadDirectory,
                PostSubdirectoryHelper.CreateNameFromPattern(post, settings.SubDirectoryPattern, settings.MaxSubdirectoryNameLength),
                filename);
        }

        /// <summary>
        /// Save the file. If the file already exists it is handled according to the supplied FileExistsAction value.
        /// </summary>
        /// <param name="path">Path to the file</param>
        /// <param name="contents">New contents of the file</param>
        /// <param name="fileExistsAction">Action to perform if the file already exists</param>
        /// <param name="loggingFunction">Logging function</param>
        /// <param name="comparableContentsFunction">Function returning the part of the contents which should be compared to find out if the file has changed. Everything except link signatures is compared by default.</param>
        /// <returns>True if the file was written, false if existing file was kept</returns>
        public static async Task<bool> Save(string path, string contents, FileExistsAction fileExistsAction,
            Action<LogMessageLevel, string, Exception> loggingFunction, Func<string, string> comparableContentsFunction = null)
        {
            contents ??= "";
            comparableContentsFunction ??= RemoveLinkSignatures;

            if (File.Exists(path))
            {
                if (fileExistsAction == FileExistsAction.KeepExisting)
                    return false;

                if (fileExistsAction != FileExistsAction.AlwaysReplace &&
                    comparableContentsFunction(await File.ReadAllTextAsync(path)) == comparableContentsFunction(contents))
                    return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));

            string temporaryFilePath = $"{path}.dwnldtmp";
            await File.WriteAllTextAsync(temporaryFilePath, contents);
            FileExistsActionHelper.DoFileExistsActionAfterDownload(path, temporaryFilePath, fileExistsAction, loggingFunction);

            return true;
        }

        /// <summary>
        /// Remove the parts of the links to patreon files which are different in every response
        /// </summary>
        public static string RemoveLinkSignatures(string text)
        {
            return _signedPathRegex.Replace(_signedQueryRegex.Replace(text, "$1"), "$1");
        }
    }
}
