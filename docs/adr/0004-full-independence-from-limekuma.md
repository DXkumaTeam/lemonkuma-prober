# Full Independence from Limekuma (No Shared Code)

Lemonkuma Prober was carved out of limekuma-printer (the original "Limekuma" project) and reimplements its own copy of the DivingFish/Lxns client code and Common models, rather than referencing Limekuma's existing implementation as a shared library, git submodule, or private package. This holds even where it costs real short-term duplication — e.g. `Union<T1,T2>` and `FractionJsonConverter` had to be copied and renamed rather than referenced. The alternative of keeping code in sync with Limekuma was rejected because it would create an awkward dependency loop: ADR-0002 has limekuma-printer migrating to *depend on* Lemonkuma as its data source, so Lemonkuma depending back on Limekuma's code would leave the two projects coupled in both directions with no clear owner of the shared logic.

## Considered alternative

Referencing Limekuma's Prober code directly (via git submodule, local `ProjectReference`, or a private NuGet package) was rejected — it optimizes for not rewriting code today, at the cost of two-way coupling that works against Lemonkuma becoming the ecosystem's independent, authoritative data source (ADR-0001, ADR-0002).
