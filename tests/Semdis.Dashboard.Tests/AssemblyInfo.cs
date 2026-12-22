// The Semdis meter is process-wide: a collector in one test would see the traffic of another, so these tests run one at a time.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]
