-- ===========================================================================
--  AI Fraud Investigation Agent - RAG schema (Step 5)
--  Unstructured knowledge (fraud-pattern playbook) stored as embedded chunks.
--  HARD RULE (design rule 3): NEVER embed transaction rows here - this store holds
--  only curated knowledge text, never rows from `transactions`.
--  Dimension 1536 matches OpenAI text-embedding-3-small (see CLAUDE.md stack).
-- ===========================================================================

CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS playbook_chunks (
    id         BIGSERIAL     PRIMARY KEY,
    source     TEXT          NOT NULL,          -- origin file, for citation/audit
    content    TEXT          NOT NULL,          -- the knowledge chunk (no transaction rows)
    embedding  vector(1536)  NOT NULL
);

-- Approximate nearest-neighbour index for cosine distance (<=>).
CREATE INDEX IF NOT EXISTS ix_playbook_embedding
    ON playbook_chunks USING hnsw (embedding vector_cosine_ops);
