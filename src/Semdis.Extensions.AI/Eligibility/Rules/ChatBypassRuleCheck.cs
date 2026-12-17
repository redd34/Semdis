using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility.Rules;

/// <summary>One built-in bypass rule: a synchronous check of a request that returns a reason to bypass or <see langword="null"/>.</summary>
/// <param name="request">The request.</param>
/// <param name="options">The options snapshot of the request.</param>
/// <param name="adapters">The trusted provider adapters.</param>
/// <returns>A reason to bypass, or <see langword="null"/> when the rule does not object.</returns>
public delegate BypassReason? ChatBypassRuleCheck(ChatRequestView request, SemdisChatOptions options, IReadOnlyList<IChatProviderAdapter> adapters);
