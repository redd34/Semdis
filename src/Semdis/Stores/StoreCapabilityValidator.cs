using System.Globalization;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.Stores;

/// <summary>
/// The default <see cref="IStoreCapabilityValidator"/>. It checks what is known at startup: the baseline, the default time to live, the size limits and
/// the in-memory component overrides. Per-entry tags and per-entry time to live arrive with each call, so a store that lacks them throws <see cref="NotSupportedException"/> at that moment.
/// </summary>
public class StoreCapabilityValidator : IStoreCapabilityValidator
{
    private static string Set(object? value) => string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.IsSetTo, value);

    /// <inheritdoc/>
    public virtual void Validate(string cacheName, SemdisCacheOptions options, IComponentRegistry registry, ISemdisStoreFactory factory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(factory);

        StoreCapabilities have = factory.Capabilities;
        string storeName = factory.GetType().Name;
        var failures = new List<string>();

        StoreCapabilities missingBaseline = StoreCapabilities.Baseline & ~have;
        if (missingBaseline != StoreCapabilities.None)
        {
            failures.Add(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.MissingBaseline, cacheName, storeName, missingBaseline));
        }

        void Require(bool needed, string setting, string value, StoreCapabilities capability)
        {
            if (needed && !have.HasFlag(capability))
            {
                failures.Add(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.SettingNeedsCapability, cacheName, setting, value, storeName, capability));
            }
        }

        Require(options.TimeToLive is { } ttl && ttl != Timeout.InfiniteTimeSpan, SemdisConstants.Settings.TimeToLive, Set(options.TimeToLive), StoreCapabilities.TimeToLive);
        Require(options.Limits.MaxEntries is not null, SemdisConstants.Settings.MaxEntries, Set(options.Limits.MaxEntries), StoreCapabilities.SizeLimits);
        Require(options.Limits.MaxBytes is not null, SemdisConstants.Settings.MaxBytes, Set(options.Limits.MaxBytes), StoreCapabilities.SizeLimits);
        Require(options.Limits.MaxTenantShare is not null, SemdisConstants.Settings.MaxTenantShare, Set(options.Limits.MaxTenantShare), StoreCapabilities.SizeLimits);
        Require(options.Sources.Save != SemdisSourceContent.None, SemdisConstants.Settings.SaveSources, Set(options.Sources.Save), StoreCapabilities.Sources);
        Require(options.Sources is { Save: not SemdisSourceContent.None, AllowRemovalBySource: true }, SemdisConstants.Settings.AllowRemovalBySource, Set(options.Sources.AllowRemovalBySource), StoreCapabilities.Tags);
        Require(registry.Normalizer is not null, SemdisConstants.Settings.UseNormalizer, SemdisConstants.Messages.IsConfigured, StoreCapabilities.ComponentOverrides);
        Require(registry.VectorIndex is not null, SemdisConstants.Settings.UseVectorIndex, SemdisConstants.Messages.IsConfigured, StoreCapabilities.ComponentOverrides);
        Require(registry.EvictionPolicy is not null, SemdisConstants.Settings.UseEvictionPolicy, SemdisConstants.Messages.IsConfigured, StoreCapabilities.ComponentOverrides);
        Require(registry.SizeEstimator is not null, SemdisConstants.Settings.UseSizeEstimator, SemdisConstants.Messages.IsConfigured, StoreCapabilities.ComponentOverrides);
        Require(registry.MatchGuard is not null, SemdisConstants.Settings.UseMatchGuard, SemdisConstants.Messages.IsConfigured, StoreCapabilities.ComponentOverrides);

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        }
    }
}
