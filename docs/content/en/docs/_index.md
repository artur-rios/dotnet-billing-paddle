---
title: Documentation
linkTitle: Documentation
weight: 20
description: >-
  Paddle Billing for ArturRios.Billing: the billing provider .NET apps sell through Paddle, a merchant of record, with.
---

`ArturRios.Billing.Paddle` is `ArturRios.Billing`'s `IBillingProvider` on Paddle Billing's REST API: transactions
opened with Paddle.js on the app's own checkout page, subscriptions, the customer portal and Paddle's signed
webhooks. Paddle is the merchant of record: it sells to the customer and handles sales tax and VAT.

> The package registers the provider from the app's settings, starts checkouts, reads where a checkout stands,
> cancels one, changes a subscription's plan and its quantity, cancels a subscription, reads whether one is
> canceled, opens the customer portal, reads the prices of the plans and products the app maps, and reads Paddle's
> signed webhooks: every operation of the contract. It is not on nuget.org until its first release. The
> [specifications](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/src/branch/develop/docs/requirements)
> are the reference for how it behaves.

## Requirements

- .NET 10.0 or later
- A Paddle account (sandbox first), with an API key, a notification destination and its secret, and the app's checkout page

## Installation

Once released:

```bash
dotnet add package ArturRios.Billing.Paddle
```
