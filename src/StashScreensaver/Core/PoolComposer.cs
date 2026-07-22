using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StashScreensaver.Config;

namespace StashScreensaver.Core;

/// <summary>
/// Builds a weighted image pool (scope §14). Runs one random sub-query per weighted criterion,
/// taking ~weight% of the pool from each, unions and dedups by image id, then tops up with a
/// general query if the weights sum to &lt; 100%. Quota model: weights are independent, may sum
/// &gt; 100%, and criteria overlap freely, so realized proportions are approximate.
/// </summary>
public sealed class PoolComposer
{
    private readonly StashClient _client;
    private readonly AppConfig _config;

    public PoolComposer(StashClient client, AppConfig config)
    {
        _client = client;
        _config = config;
    }

    public async Task<List<ImageData>> ComposeAsync(int poolSize, CancellationToken ct = default)
    {
        var byId = new Dictionary<string, ImageData>();

        foreach (var c in _config.WeightedCriteria)
        {
            if (c.WeightPercent <= 0 || c.Id <= 0) continue;
            int take = Math.Max(1, (int)Math.Ceiling(c.WeightPercent / 100.0 * poolSize));
            var images = await _client.FetchByCriterionAsync(_config, c, take, ct).ConfigureAwait(false);
            foreach (var img in images)
                byId[img.Id] = img;
        }

        // Top up to the target size with generally-filtered random images.
        if (byId.Count < poolSize)
        {
            var general = await _client.FetchGeneralAsync(_config, poolSize, ct).ConfigureAwait(false);
            foreach (var img in general)
            {
                if (byId.Count >= poolSize) break;
                byId.TryAdd(img.Id, img);
            }
        }

        var list = byId.Values.ToList();
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }
}
