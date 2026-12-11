# 002 - Embeddings: OpenAI text-embedding-3-small behind IEmbedder

## Context
RAG (Step 5) needs embeddings. Voyage AI was the original stack pick, but it needs a second
API key; design rule 4 says start simple and add the next level only when the current one breaks.

## Decision
OpenAI `text-embedding-3-small` (1536-dim) for dev, behind an `IEmbedder` interface
(chosen 2026-11-26).

## Consequences
No second API key; RAG could start immediately. The pgvector column is `vector(1536)`.

## Revisit when
Switching to Voyage AI: change one registration + the pgvector column dimension.
