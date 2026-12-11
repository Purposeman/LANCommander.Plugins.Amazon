using System.Text.Json.Serialization;
using LANCommander.Plugins.Amazon.Jobs;
using LANCommander.Plugins.Amazon.Storage;

namespace LANCommander.Plugins.Amazon;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AmazonPluginSettings))]
[JsonSerializable(typeof(List<StoredAmazonAccount>))]
[JsonSerializable(typeof(Dictionary<string, AmazonImportRecord>))]
[JsonSerializable(typeof(List<AmazonImportJobSnapshot>))]
internal sealed partial class AmazonJsonContext : JsonSerializerContext;
