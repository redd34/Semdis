# ADR 0033: The calibrator corrects for trying many thresholds

**What this is:** the decision on how `ThresholdCalibrator` turns matches that somebody has checked by hand into a threshold, and what it promises. Read it before you change the statistics, or when you ask why it wants so many labels.

- **Status:** Accepted.

## Context

`ServeSimilarityThreshold` decides which cached answers users get without a model call, and no value fits every model and traffic. The [guide](../guides/choosing-a-threshold.md) told people to read a sample of the would-be hits and to raise the threshold until wrong ones are rare. That leaves two traps:

- **A small sample hides the risk.** No wrong match among 50 still allows a true wrong rate of almost 6%, at 95% confidence.
- **Trying many values finds a lucky one.** With 20 thresholds to choose from, the best-looking one is often good only in this sample.

## Decision

- **The wrong rate is a share of the hits by meaning:** the wrong hits divided by all hits at or above the threshold. It is not a share of all requests, and exact hits are left out.
- **The thresholds to try are fixed before looking at the labels:** the threshold of the cache while the matches were collected, then every hundredth above it, up to 0.99.
- **Each one is tested with an exact binomial test:** if the true wrong rate were just at the limit, how likely are so few wrong hits? The threshold passes when that chance is small enough.
- **Small enough is `(1 - confidence)` divided by the number of thresholds** (the Bonferroni correction). It covers all the tries together, so the lowest threshold that passes can be returned.
- **Nothing below the observed threshold is returned,** because no match below it was ever seen. So `observedThreshold` is a required argument.
- **The upper bound of the wrong rate** in the result is the one-sided Clopper-Pearson bound with the same correction.
- **An instance behind an interface** (`IThresholdCalibrator`), like every service in this repository. It is not in the container, because it is used by hand or from a tool, not by a cache. It never changes a threshold itself.

The code is in `src/Semdis/Calibration/ThresholdCalibrator.cs`.

Rejected:

- **No correction.** The result would claim more than it can.
- **Testing from the highest threshold down, and stopping at the first failure.** It needs no correction, but it stops at once: very few hits are that high, so the first test already fails.
- **Assuming that the wrong rate falls as the similarity rises.** It would need fewer labels, but it is not always true. Two questions that differ in one number can score above 0.97.

## Consequences

- If the labels are a random sample of independent would-be hits, the chance that the returned threshold has a true wrong rate above the limit is at most `1 - confidence`. The code cannot see that a sample is not random or that a label is wrong.
- It is careful. It asks for more labels than a rule without the correction, and usually returns a threshold a few hundredths above the lowest one that is really safe.
- In a simulation with made-up data (24,000 runs, a limit of 5%, confidence 95%) the worst setting returned an unsafe threshold in 0.7% of the runs, where 5% are allowed. In that setting the true wrong rate was 5.1% at every similarity.
- A low limit needs many labels: 297 for 2% and 597 for 1%, from a threshold of 0.80, when none of them is wrong.

## Related

- [Choosing a threshold: calibrate with your own traffic](../guides/choosing-a-threshold.md#calibrate-with-your-own-traffic)
- [ADR 0012: Serve mode](0012-serve-mode.md)
- [Decisions index](README.md)
