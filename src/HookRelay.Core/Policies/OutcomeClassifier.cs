using HookRelay.Core.Enums;

namespace HookRelay.Core.Policies;

public static class OutcomeClassifier
{
    public static DeliveryDecision Classify(AttemptOutcome outcome, int? statusCode) => outcome switch
    {
        AttemptOutcome.Success => DeliveryDecision.Success,
        AttemptOutcome.Timeout or AttemptOutcome.NetworkError => DeliveryDecision.Retry,
        _ => statusCode is 408 or 429 or >= 500 ? DeliveryDecision.Retry : DeliveryDecision.PermanentFailure,
    };
}
