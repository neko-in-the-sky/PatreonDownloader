using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PatreonDownloader.Implementation
{
    /// <summary>
    /// Raw response of the "posts" api endpoint, used to split it into self-contained data of individual posts
    /// </summary>
    internal sealed class PostDataPage
    {
        //Attributes which change only when the post is edited. Like counts, links to files, etc. are different on every request.
        private static readonly string[] _comparableAttributes =
            { "title", "content", "content_json_string", "embed", "post_type", "published_at" };

        private readonly Dictionary<string, JObject> _posts;
        private readonly Dictionary<(string Type, string Id), JObject> _included;

        public PostDataPage(string json)
        {
            JObject page = Parse(json);
            _posts = new Dictionary<string, JObject>();
            foreach (JObject post in GetObjects(page["data"]).Where(x => (string)x["type"] == "post"))
                _posts.TryAdd((string)post["id"], post);

            _included = IndexIncluded(page);
        }

        /// <summary>
        /// Get json containing the post and all included entries it refers to
        /// </summary>
        public string GetPostJson(string postId)
        {
            JObject post = _posts[postId];
            JArray included = new JArray();

            HashSet<(string, string)> visited = new HashSet<(string, string)>();
            Queue<JObject> queue = new Queue<JObject>();
            queue.Enqueue(post);
            while (queue.Count > 0)
            {
                foreach ((string Type, string Id) reference in GetReferences(queue.Dequeue()))
                {
                    if (!visited.Add(reference) || !_included.TryGetValue(reference, out JObject entry))
                        continue;

                    included.Add(entry);
                    queue.Enqueue(entry);
                }
            }

            return new JObject { ["data"] = post, ["included"] = included }.ToString(Formatting.Indented);
        }

        /// <summary>
        /// Get the part of the json returned by <see cref="GetPostJson"/> which changes only when the post is edited
        /// </summary>
        public static string GetComparableContents(string postJson)
        {
            JObject root;
            try
            {
                root = Parse(postJson);
            }
            catch (JsonException)
            {
                return postJson; //damaged file, never equal to a valid one
            }

            JObject post = root["data"] as JObject;
            JObject attributes = post?["attributes"] as JObject;
            Dictionary<(string Type, string Id), JObject> included = IndexIncluded(root);

            JObject comparable = new JObject();
            foreach (string name in _comparableAttributes)
                comparable[name] = attributes?[name] ?? JValue.CreateNull();

            comparable["post_file"] = (attributes?["post_file"] as JObject)?["name"] ?? JValue.CreateNull();
            comparable["media"] = new JArray(GetReferences(post)
                .Where(x => x.Type == "media")
                .Distinct()
                .OrderBy(x => x.Id, System.StringComparer.Ordinal)
                .Select(x => new JArray(x.Id,
                    included.TryGetValue(x, out JObject media) ? (string)media["attributes"]?["file_name"] : null)));

            return AdditionalFileHelper.RemoveLinkSignatures(comparable.ToString(Formatting.None));
        }

        private static JObject Parse(string json)
        {
            //Dates should be kept exactly as they were returned by the server
            using (JsonTextReader reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        private static Dictionary<(string Type, string Id), JObject> IndexIncluded(JObject root)
        {
            Dictionary<(string Type, string Id), JObject> included = new Dictionary<(string Type, string Id), JObject>();
            foreach (JObject entry in GetObjects(root["included"]))
                included.TryAdd(((string)entry["type"], (string)entry["id"]), entry);

            return included;
        }

        private static IEnumerable<(string Type, string Id)> GetReferences(JObject entry)
        {
            if (entry?["relationships"] is not JObject relationships)
                return Enumerable.Empty<(string Type, string Id)>();

            return relationships.PropertyValues()
                .OfType<JObject>()
                .SelectMany(x => GetObjects(x["data"]))
                .Select(x => ((string)x["type"], (string)x["id"]));
        }

        private static IEnumerable<JObject> GetObjects(JToken token)
        {
            return token is JObject single ? new[] { single } : (token as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();
        }
    }
}
