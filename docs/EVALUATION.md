# Evaluation on synthetic data

Written by `dotnet run --project tools/FraudAlert.Simulator -- train ...`; do not edit by hand.

The data is invented, and the fraud scenarios were written by the same person as the rules. These numbers show
that the pieces work together. They say nothing about how the service would do on real transactions.

Some fraud cannot be seen one transaction at a time. The tiny purchases that test a stolen card look like any
other coffee, and the first payments into a mule account look like any other transfer. That is why the last
column counts attacks: was at least one transaction of the attack flagged?

### Rules only

167,014 transactions, 767 fraudulent (0.5%)

| Measure | Result |
|---|---|
| Fraudulent transactions flagged (recall) | 68.1% |
| Alerts that were fraud (precision) | 79.6% |
| Normal transactions flagged | 0.08% |

| Scenario | Fraudulent transactions flagged | Attacks noticed at least once |
|---|---|---|
| account_takeover | 91 of 91 | 46 of 46 |
| card_testing | 57 of 276 | 50 of 50 |
| cloned_card | 82 of 82 | 43 of 43 |
| mule_account | 59 of 85 | 10 of 10 |
| structuring | 233 of 233 | 58 of 58 |

### Rules and model

167,014 transactions, 767 fraudulent (0.5%)

| Measure | Result |
|---|---|
| Fraudulent transactions flagged (recall) | 70.1% |
| Alerts that were fraud (precision) | 79.9% |
| Normal transactions flagged | 0.08% |

| Scenario | Fraudulent transactions flagged | Attacks noticed at least once |
|---|---|---|
| account_takeover | 91 of 91 | 46 of 46 |
| card_testing | 57 of 276 | 50 of 50 |
| cloned_card | 82 of 82 | 43 of 43 |
| mule_account | 75 of 85 | 10 of 10 |
| structuring | 233 of 233 | 58 of 58 |
