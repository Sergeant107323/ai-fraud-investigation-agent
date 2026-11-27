// SqlCapture uses a process-wide ActivityListener and the canned LLM queue is shared by the
// fixture, so tests must not interleave.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
