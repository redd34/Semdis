using System.Runtime.InteropServices;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Eligibility;

namespace Semdis.Extensions.AI.Sources;

/// <summary>A fresh answer that is about to be cached, for an application that adds the sources it found itself.</summary>
/// <param name="Request">A read-only snapshot of the request. Do not keep it after the call returns.</param>
/// <param name="Answer">The answer text.</param>
/// <param name="Citations">The sources that the model cited in the answer; empty when it cited none.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ChatSourceContext(ChatRequestView Request, string Answer, IReadOnlyList<CachedSource> Citations);
