using FraudAlert.Domain.Alerts;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;

namespace FraudAlert.UnitTests;

public class AlertTests
{
    private static Alert Raise(Decision decision = Decision.Review, string code = "VELOCITY") =>
        Alert.Raise(Guid.NewGuid(), new RiskAssessment(50, decision, [new Signal(code, 50, "")], null, null), Given.Now);

    [Theory]
    [InlineData(Decision.Review, "VELOCITY", AlertSeverity.Medium)]
    [InlineData(Decision.Decline, "VELOCITY", AlertSeverity.High)]
    [InlineData(Decision.Decline, "BLOCKLIST", AlertSeverity.Critical)]
    public void Severity(Decision decision, string code, AlertSeverity expected) =>
        Assert.Equal(expected, Raise(decision, code).Severity);

    [Fact]
    public void Approved_transactions_raise_no_alert() =>
        Assert.Throws<ArgumentException>(() => Raise(Decision.Approve));

    [Fact]
    public void Every_step_is_recorded_with_its_actor()
    {
        var alert = Raise();
        alert.AssignTo("ayse", Given.Now);
        alert.Close("ayse", AlertOutcome.ConfirmedFraud, "Customer denied it", Given.Now);

        Assert.Equal(AlertStatus.Closed, alert.Status);
        Assert.Equal(
            [(AlertEventType.Created, "system"), (AlertEventType.Assigned, "ayse"), (AlertEventType.Closed, "ayse")],
            alert.Events.Select(e => (e.Type, e.Actor)));
    }

    [Fact]
    public void Assigning_twice_to_the_same_person_changes_nothing()
    {
        var alert = Raise();
        alert.AssignTo("ayse", Given.Now);
        alert.AssignTo("ayse", Given.Now);
        Assert.Equal(2, alert.Events.Count);
    }

    [Fact]
    public void Only_the_assigned_analyst_can_close()
    {
        var alert = Raise();
        Assert.Throws<AlertWorkflowException>(() => alert.Close("ayse", AlertOutcome.FalsePositive, "Looks fine", Given.Now));
        alert.AssignTo("ayse", Given.Now);
        Assert.Throws<AlertWorkflowException>(() => alert.Close("mehmet", AlertOutcome.FalsePositive, "Looks fine", Given.Now));
    }

    [Fact]
    public void A_closed_alert_stays_closed()
    {
        var alert = Raise();
        alert.AssignTo("ayse", Given.Now);
        alert.Close("ayse", AlertOutcome.FalsePositive, "Known customer", Given.Now);
        Assert.Throws<AlertWorkflowException>(() => alert.AssignTo("mehmet", Given.Now));
        Assert.Throws<AlertWorkflowException>(() => alert.Close("ayse", AlertOutcome.ConfirmedFraud, "Changed my mind", Given.Now));
    }
}
