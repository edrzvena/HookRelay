using HookRelay.Core.Enums;
using HookRelay.Core.Policies;

namespace HookRelay.Tests.Unit.Policies;

public class OutcomeClassifierTests
{
    [Theory]
    [InlineData(AttemptOutcome.Success, 200, DeliveryDecision.Success)]
    [InlineData(AttemptOutcome.Success, 204, DeliveryDecision.Success)]
    [InlineData(AttemptOutcome.Timeout, null, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.NetworkError, null, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.HttpError, 408, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.HttpError, 429, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.HttpError, 500, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.HttpError, 503, DeliveryDecision.Retry)]
    [InlineData(AttemptOutcome.HttpError, 301, DeliveryDecision.PermanentFailure)]
    [InlineData(AttemptOutcome.HttpError, 400, DeliveryDecision.PermanentFailure)]
    [InlineData(AttemptOutcome.HttpError, 404, DeliveryDecision.PermanentFailure)]
    public void Classify(AttemptOutcome outcome, int? code, DeliveryDecision expected) =>
        Assert.Equal(expected, OutcomeClassifier.Classify(outcome, code));
}
