# 001 - Model: OpenAI via the Semantic Kernel connector

## Context
Spike on 2026-11-26: Anthropic.SDK 5.10.0 is binary-incompatible with Semantic Kernel 1.82.0.
SK forces Microsoft.Extensions.AI (MEAI) >= 10.5.0; Anthropic.SDK calls a 10.3.0 API that
10.5 removed (MissingMethodException at runtime). Anthropic.SDK's own automatic function
calling works fine WITHOUT SK.

## Decision
OpenAI through the first-party `Microsoft.SemanticKernel.Connectors.OpenAI`, behind
`IChatCompletionService`. Dev model `gpt-4.1-mini` (config key `OpenAI:Model`, swappable).

## Consequences
Vendor/model swap is a one-line registration change; agent code never depends on the vendor.

## Revisit when
SK or Anthropic.SDK moves to a MEAI version the other accepts (the version matrix aligns).
