// The Semdis meter and activity source are static, so listeners of one test would see (and slow) the hot path of another.
// The allocation guard needs a quiet process, so tests in this assembly run one at a time. The suite is fast enough for that.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]
