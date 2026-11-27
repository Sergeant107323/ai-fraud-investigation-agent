namespace FraudAgent.Agent.Policy;

// Thrown by the Policy Gate when a tool call outside the allow-list is attempted.
public sealed class PolicyViolationException(string message) : Exception(message);
