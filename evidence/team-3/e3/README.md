# The README quickstart does not compile as written

**Kind:** defect. **Size:** S. **Engine change:** none (docs and sample).

**Problem.** The quickstart says it "runs offline" and that `ToyEmbedder` is in the linked file (`README.md:31`). Copy the block, the five
usings it lists and that file: CS0234, because `samples/Semdis.Quickstart/ToyEmbedder.cs:2` needs `Constants/QuickstartConstants.cs`,
which the README never mentions. You then also need `using Semdis.Quickstart;`, which is not in the list.

**Who.** Anyone trying Semdis from NuGet without cloning the repo. It is the first thing on the package page.

**Run.** `./run.sh`: A as written (fails), B with the two missing pieces (prints the README's expected line), C the proposed block.

**Proposal.** Put a small self-contained embedder in the README block (`quickstart-fixed.cs`, one file, compiles and hits), and have CI build
that block from an empty project against the packed packages so it cannot rot.

**API impact.** None.
**Risks.** A longer README block. The toy in `quickstart-fixed.cs` scores 1.00 where the sample scores 0.95; update the expected line.
**First step.** Replace the block with `quickstart-fixed.cs`.
**Not tested.** The other README snippets (they use placeholders such as `HttpScopeResolver`).
