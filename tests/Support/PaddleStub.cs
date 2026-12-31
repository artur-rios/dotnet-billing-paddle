using System.Net;
using System.Text.Json;
using System.Web;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Billing.Paddle.Tests.Support;

/// <summary>
///     Paddle's REST API, stubbed: every request the provider under test makes goes through
///     <see cref="Transport" /> and reaches <see cref="Handler" />, which records it and never opens a connection.
/// </summary>
/// <remarks>
///     <para>
///         The package's own tests start one (<see cref="Start" />), program <see cref="Handler" /> with Paddle's
///         answers by method and path, take a provider registered the way an app registers it
///         (<see cref="Provider" />), and read what was sent in <see cref="Requests" /> and what was logged in
///         <see cref="Logs" />.
///     </para>
///     <para>
///         The conformance kit programs it in neutral terms instead (<see cref="Answer" />): an answer queued for an
///         operation is turned into Paddle's route and JSON body when that operation's next request arrives, whatever
///         id the request names, and each request is recorded in <see cref="Calls" /> under its operation. A status
///         queued for a read of a checkout is the status of the transaction that read names, reported exactly as given,
///         one of Paddle's or not. Each of the kit's nine operations has its route (<see cref="OperationOf" />,
///         <see cref="Serve" />). The bodies of Paddle's events (<see cref="SubscriptionEventBody" />,
///         <see cref="PurchaseEventBody" />, <see cref="MalformedEventBody" />) are <see cref="PaddleEvents" />',
///         in the kit's terms: writing one is no call, and records none.
///     </para>
///     <para>
///         A status queued for a cancel of a checkout is the status of the transaction that cancel names: the stub
///         reports it to the read the cancel starts with and, when it is one Paddle cancels a transaction in
///         (<c>draft</c> or <c>ready</c>), accepts the request that cancels it. While a cancel's answer waits, a read
///         of a transaction is that cancel's; with none waiting, it is a read of a checkout's state. An expiry the
///         kit gives is reported nowhere: Paddle's transactions have none.
///     </para>
///     <para>
///         An Ok answer queued for a plan change, or for a quantity change, accepts it: the stub reports, to the read
///         the change starts with, a subscription of its own (one item, of <see cref="SubscriptionPriceId" />, for
///         <see cref="SubscriptionQuantity" /> seats), since the kit names none, and accepts the request that
///         replaces its items, answering the subscription with the item sent. The two changes make the same two
///         requests: while a quantity change's answer waits, a read of a subscription and a request that replaces
///         its items are that quantity change's; with none waiting, they are recorded as a plan change's.
///     </para>
///     <para>
///         An Ok answer queued for a cancellation of a subscription accepts it, whatever subscription the request
///         names: the stub answers that subscription <c>canceled</c> when the request asks for <c>immediately</c>,
///         and still <c>active</c> with the cancellation scheduled otherwise, as Paddle does. The request's path
///         alone says it is a cancellation's, so its call is recorded with <see cref="StubCall.CancellationTiming" />
///         read from its <c>effective_from</c>, and with none when the request says neither of Paddle's two words.
///         A cancellation asks for nothing back, so the answer that is not what was asked is, for it, one that is
///         not JSON.
///     </para>
///     <para>
///         A status queued for a read of whether a subscription is canceled is the status of the subscription that
///         read names, reported exactly as given, one of Paddle's or not, with a cancellation the kit says is
///         scheduled as Paddle's <c>scheduled_change</c>; an Ok answer, which gives no status, reports the
///         subscription <c>active</c>. That read is the request a plan change and a quantity change start with: it
///         is a quantity change's while that change's answer waits, the read of a subscription's state while that
///         read's answer waits, and a plan change's otherwise.
///     </para>
///     <para>
///         An Ok answer queued for a portal session accepts it, whatever customer the request names: the stub
///         answers a session of that customer, with the general overview address
///         (<see cref="PortalOverviewUrl" />) and the links of each subscription the request named. The request's
///         path alone says it is a portal session's: one under a customer's id, where the list of customers itself
///         is searched and added to by a checkout.
///     </para>
///     <para>
///         An Ok answer queued for a read of the prices lists them: to each request, the stub answers one page, the
///         last, with a price for every id the request asks for that <see cref="Prices" /> holds, each of
///         <see cref="PriceMinorUnits" /> in <see cref="PriceCurrency" />, as Paddle lists only the prices asked for
///         that the account has. The package may ask for its prices in more than one request: the answer serves
///         each of them, and is used up by the one after which every id of <see cref="Prices" /> has been asked
///         for.
///     </para>
/// </remarks>
public sealed class PaddleStub : IBillingProviderStub, IDisposable
{
    /// <summary>Where a transaction is created.</summary>
    public const string TransactionsPath = "/transactions";

    /// <summary>Where customers are listed and created.</summary>
    public const string CustomersPath = "/customers";

    /// <summary>Where subscriptions are: one is read and changed under it, by its id.</summary>
    public const string SubscriptionsPath = "/subscriptions";

    /// <summary>Where prices are listed.</summary>
    public const string PricesPath = "/prices";

    /// <summary>Paddle's code for a customer created with an email another customer has.</summary>
    public const string CustomerAlreadyExists = "customer_already_exists";

    /// <summary>
    ///     The price of the subscription the stub reports to a read the kit's answer serves: the kit names none.
    /// </summary>
    public const string SubscriptionPriceId = "pri_fake_stub_of_a_subscription";

    /// <summary>The seats of that subscription.</summary>
    public const int SubscriptionQuantity = 3;

    /// <summary>
    ///     The customer portal the stub's sessions open: made up, at the address of the sandbox's portal.
    /// </summary>
    public const string PortalUrl = "https://sandbox-customer-portal.paddle.com/cpl_fake_stub";

    /// <summary>The temporary token the stub's portal links carry: made up, and none of Paddle's.</summary>
    public const string PortalToken = "pga_fake_stub_token";

    /// <summary>
    ///     The general overview address of the stub's portal sessions, as Paddle writes one: the portal, the page,
    ///     and the token that lets its holder in.
    /// </summary>
    public const string PortalOverviewUrl = $"{PortalUrl}?action=overview&token={PortalToken}";

    /// <summary>
    ///     The one currency the prices the stub lists for the kit are in: a Paddle price has one
    ///     <c>unit_price</c>, in one currency, and the fixture declares this one.
    /// </summary>
    public const string PriceCurrency = "USD";

    /// <summary>
    ///     What each price the stub lists for the kit costs, as Paddle writes an amount: a string of digits, in the
    ///     currency's minor units.
    /// </summary>
    public const string PriceMinorUnits = "2900";

    // What follows a subscription's id in the address it is canceled at.
    private const string CancelSegment = "/cancel";

    // What follows a customer's id in the address a portal session is created at.
    private const string PortalSessionsSegment = "/portal-sessions";

    // The customer of the events the stub writes for the kit, which names none.
    private const string EventCustomerId = "ctm_fake_stub_of_an_event";

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = false };

    private readonly Lock _gate = new();
    private readonly List<StubCall> _calls = [];
    private readonly Dictionary<ProviderOperations, Queue<StubAnswer>> _answers = [];
    private readonly Dictionary<string, string> _customers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pricesAsked = new(StringComparer.Ordinal);
    private readonly List<ServiceProvider> _services = [];
    private int _made;

    /// <summary>Creates a stub that has received nothing and answers nothing yet.</summary>
    public PaddleStub() => Transport = new Router(this);

    /// <summary>
    ///     Paddle's answers, queued by method and path, and every request received. A request no answer is queued for
    ///     is answered with a server error.
    /// </summary>
    public ProgrammableHttpHandler Handler { get; } = new();

    /// <summary>
    ///     The handler the provider's typed client sends through: it gives the request to the kit's queued answers,
    ///     then to <see cref="Handler" />.
    /// </summary>
    public HttpMessageHandler Transport { get; }

    /// <summary>Every line the providers and clients this stub built have logged.</summary>
    public LogCapture Logs { get; } = new();

    /// <summary>Every request Paddle received, in the order it arrived.</summary>
    public IReadOnlyList<RecordedRequest> Requests => Handler.Requests;

    /// <summary>
    ///     The reference proof options the provider was registered with: the names a checkout's reference and proof are
    ///     read under in <c>custom_data</c>, and written under in an event.
    /// </summary>
    public ReferenceProofOptions ProofOptions { get; set; } = ReferenceProofOptions.Default;

    /// <summary>
    ///     The price map the provider was registered with: an event the kit describes by a plan code and cycle, or by
    ///     a product code, is written with the Paddle price id this maps it to. <see cref="Provider" /> sets it from
    ///     the settings it registers; a fixture sets it from its own.
    /// </summary>
    public PlanMap Prices { get; set; } = PlanMap.Parse(PaddleSettings.PriceIds, PaddleSettings.PriceIdsName);

    /// <inheritdoc />
    public IReadOnlyList<StubCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>Where one transaction is read, as the request's address carries it: its id escaped.</summary>
    public static string TransactionPath(string id) => $"{TransactionsPath}/{Uri.EscapeDataString(id)}";

    /// <summary>Where one subscription is read and changed, as a request's address carries it: its id escaped.</summary>
    public static string SubscriptionPath(string id) => $"{SubscriptionsPath}/{Uri.EscapeDataString(id)}";

    /// <summary>
    ///     Where one subscription is canceled, as the request's address carries it: its id escaped, then
    ///     <c>/cancel</c>.
    /// </summary>
    public static string SubscriptionCancelPath(string id) => $"{SubscriptionPath(id)}{CancelSegment}";

    /// <summary>
    ///     Where a customer's portal session is created, as the request's address carries it: the customer's id
    ///     escaped, then <c>/portal-sessions</c>.
    /// </summary>
    public static string PortalSessionsPath(string customerId) =>
        $"{CustomersPath}/{Uri.EscapeDataString(customerId)}{PortalSessionsSegment}";

    /// <summary>Starts a stub for one test.</summary>
    public static PaddleStub Start() => new();

    /// <summary>
    ///     A provider registered the way an app registers it, from <see cref="PaddleSettings.Valid" /> unless the test
    ///     gives its own settings, sending every request to this stub and logging into <see cref="Logs" />.
    /// </summary>
    public IBillingProvider Provider(Dictionary<string, string?>? settings = null,
        PaddleRegistrationOptions? options = null) =>
        Services(settings, options).GetRequiredService<IBillingProvider>();

    /// <summary>The registration's client, over this stub.</summary>
    internal PaddleClient Client() => Services(null, null).GetRequiredService<PaddleClient>();

    /// <inheritdoc />
    public void Answer(ProviderOperations operation, StubAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        lock (_gate)
        {
            if (!_answers.TryGetValue(operation, out var queue))
            {
                _answers[operation] = queue = new Queue<StubAnswer>();
            }

            queue.Enqueue(answer);
        }
    }

    /// <summary>
    ///     The body of the <c>subscription.*</c> notification Paddle sends for a subscription in the event's status,
    ///     unsigned: the status exactly as given; one item, for one seat, of the price <see cref="Prices" /> maps the
    ///     plan and cycle to, or of a price it maps to nothing when the event names no plan; a scheduled cancellation
    ///     as Paddle's <c>scheduled_change</c>, with the billing period ending then; and the reference and the proof in
    ///     <c>custom_data</c>, each under its name in <see cref="ProofOptions" /> when given, and no such field when
    ///     null.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     <see cref="Prices" /> holds no price for the plan and cycle.
    /// </exception>
    public string SubscriptionEventBody(StubSubscriptionEvent subscriptionEvent)
    {
        ArgumentNullException.ThrowIfNull(subscriptionEvent);

        var status = subscriptionEvent.RawStatus;
        var priceId = subscriptionEvent.PlanCode is { } plan
            ? Prices.IdFor(plan, subscriptionEvent.Cycle) ?? throw new InvalidOperationException(
                $"The stub's price map holds no price for the plan '{plan}' and the cycle {subscriptionEvent.Cycle}.")
            : PaddleEvents.UnmappedPriceId;
        var cancelsAt = subscriptionEvent.CancelsAt is { } scheduled ? PaddleEvents.Time(scheduled) : null;

        // Paddle writes no billing period for a subscription that is paused or canceled.
        var periodEndsAt = cancelsAt ?? (status is "paused" or "canceled"
            ? null
            : PaddleEvents.Time(subscriptionEvent.OccurredAt.AddDays(30)));

        return PaddleEvents.Subscription(
            status switch
            {
                "trialing" => "subscription.trialing",
                "active" => "subscription.activated",
                "past_due" => "subscription.past_due",
                "paused" => "subscription.paused",
                "canceled" => "subscription.canceled",
                _ => "subscription.updated"
            },
            status,
            priceId,
            subscriptionId: subscriptionEvent.SubscriptionId,
            customerId: EventCustomerId,
            eventId: subscriptionEvent.EventId,
            occurredAt: PaddleEvents.Time(subscriptionEvent.OccurredAt),
            periodEndsAt: periodEndsAt,
            scheduledAction: cancelsAt is null ? null : "cancel",
            scheduledAt: cancelsAt,
            customData: CustomData(subscriptionEvent.Reference, subscriptionEvent.Proof));
    }

    /// <summary>
    ///     The body of the <c>transaction.completed</c> notification Paddle sends for a paid one-off purchase,
    ///     unsigned: a transaction with no subscription, of one unit of the price <see cref="Prices" /> maps the
    ///     product to, paid in US dollars, with the reference and the proof in <c>custom_data</c>, each under its name
    ///     in <see cref="ProofOptions" /> when given, and no such field when null.
    /// </summary>
    /// <exception cref="InvalidOperationException"><see cref="Prices" /> holds no price for the product.</exception>
    public string PurchaseEventBody(StubPurchaseEvent purchaseEvent)
    {
        ArgumentNullException.ThrowIfNull(purchaseEvent);

        var priceId = Prices.IdFor(purchaseEvent.ProductCode, null) ?? throw new InvalidOperationException(
            $"The stub's price map holds no price for the product '{purchaseEvent.ProductCode}'.");

        return PaddleEvents.Transaction(
            transactionId: purchaseEvent.PurchaseId,
            priceId: priceId,
            customerId: EventCustomerId,
            eventId: purchaseEvent.EventId,
            occurredAt: PaddleEvents.Time(purchaseEvent.OccurredAt),
            customData: CustomData(purchaseEvent.Reference, purchaseEvent.Proof));
    }

    /// <summary>
    ///     A body Paddle would never send, unsigned: a notification without the <c>event_id</c> every event of
    ///     Paddle's carries, which the package reads Unreadable once it is signed.
    /// </summary>
    public string MalformedEventBody() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["event_type"] = "subscription.updated",
        ["occurred_at"] = PaddleEvents.OccurredAt,
        ["notification_id"] = "ntf_fake_stub_malformed",
        ["data"] = new Dictionary<string, object?> { ["id"] = "sub_fake_stub_malformed", ["status"] = "active" }
    }, s_json);

    /// <summary>Disposes the services the stub built its providers and clients from.</summary>
    public void Dispose()
    {
        foreach (var services in _services)
        {
            services.Dispose();
        }

        _services.Clear();
    }

    /// <summary>A transaction as Paddle answers it, with the fields the package reads and those around them.</summary>
    public static string Transaction(string id, string status = "draft", string? customerId = null,
        string checkoutUrl = PaddleSettings.CheckoutUrl) => Data(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["status"] = status,
            ["customer_id"] = customerId,
            ["subscription_id"] = null,
            ["origin"] = "api",
            ["collection_mode"] = "automatic",
            ["checkout"] = new Dictionary<string, object?> { ["url"] = $"{checkoutUrl}?_ptxn={id}" }
        });

    /// <summary>
    ///     A subscription as Paddle answers it, read or changed: one item, of a price and a number of seats, with the
    ///     fields the package reads and those around them.
    /// </summary>
    public static string Subscription(string id, string priceId, int quantity, string status = "active") =>
        SubscriptionOf(id, status, PaddleEvents.SubscriptionItem(priceId, quantity, null));

    /// <summary>A subscription as Paddle answers it, with exactly the items the test gives.</summary>
    public static string SubscriptionOf(string id, string status, params Dictionary<string, object?>[] items) =>
        Data(PaddleEvents.SubscriptionData(id, status, items: items));

    /// <summary>
    ///     A subscription as Paddle answers the request that cancels it: <c>canceled</c>, with no billing period left,
    ///     when it is canceled at once; still <c>active</c>, with the cancellation as its <c>scheduled_change</c> for
    ///     the end of its billing period, when it is canceled then.
    /// </summary>
    public static string CanceledSubscription(string id, bool atPeriodEnd = false) => Data(atPeriodEnd
        ? PaddleEvents.SubscriptionData(id, scheduledAction: "cancel", scheduledAt: PaddleEvents.PeriodEndsAt)
        : PaddleEvents.SubscriptionData(id, "canceled", periodEndsAt: null));

    /// <summary>
    ///     A customer portal session as Paddle answers the one it created: the customer, the general overview
    ///     address, and, for each subscription the request named, that subscription's own links. Every link carries
    ///     the session's temporary token.
    /// </summary>
    public static string PortalSession(string customerId, IEnumerable<string>? subscriptionIds = null,
        string overviewUrl = PortalOverviewUrl, string id = "cpls_fake_0001") => Data(
        new Dictionary<string, object?>
        {
            ["id"] = id,
            ["customer_id"] = customerId,
            ["urls"] = new Dictionary<string, object?>
            {
                ["general"] = new Dictionary<string, object?> { ["overview"] = overviewUrl },
                ["subscriptions"] = (subscriptionIds ?? []).Select(subscriptionId =>
                    new Dictionary<string, object?>
                    {
                        ["id"] = subscriptionId,
                        ["cancel_subscription"] = PortalLink("cancel_subscription", subscriptionId),
                        ["update_subscription_payment_method"] =
                            PortalLink("update_subscription_payment_method", subscriptionId),
                        ["view_subscription"] = PortalLink("view_subscription", subscriptionId)
                    }).ToList()
            },
            ["created_at"] = PaddleEvents.OccurredAt
        });

    /// <summary>
    ///     A price as Paddle lists it, with the fields the package reads and those around them: its
    ///     <c>unit_price</c>, the amount a string of digits in the currency's minor units, and the overrides Paddle
    ///     sells it at in other countries, which the package does not report.
    /// </summary>
    public static Dictionary<string, object?> PriceEntity(string id, string amount = PriceMinorUnits,
        string currency = PriceCurrency, string? interval = "month")
    {
        var overrides = new[]
        {
            new Dictionary<string, object?>
            {
                ["country_codes"] = new[] { "BR" },
                ["unit_price"] = new Dictionary<string, object?> { ["amount"] = "14900", ["currency_code"] = "BRL" }
            }
        };

        return new Dictionary<string, object?>
        {
            ["id"] = id,
            ["product_id"] = "pro_fake_stub",
            ["type"] = "standard",
            ["description"] = "A price of the stub's.",
            ["name"] = null,
            ["billing_cycle"] = interval is null
                ? null
                : new Dictionary<string, object?> { ["interval"] = interval, ["frequency"] = 1 },
            ["trial_period"] = null,
            ["tax_mode"] = "account_setting",
            ["unit_price"] = new Dictionary<string, object?> { ["amount"] = amount, ["currency_code"] = currency },
            ["unit_price_overrides"] = overrides,
            ["quantity"] = new Dictionary<string, object?> { ["minimum"] = 1, ["maximum"] = 100 },
            ["status"] = "active",
            ["custom_data"] = null
        };
    }

    /// <summary>
    ///     A page of prices as Paddle answers a listing: the prices, and <c>meta.pagination</c> with whether another
    ///     page follows and the address Paddle gives for it, which it always writes, on the last page too, and which
    ///     the package never asks for: by default one of Paddle's own, after the page's last price.
    /// </summary>
    public static string PricePage(IEnumerable<Dictionary<string, object?>> prices, bool hasMore = false,
        string? next = null)
    {
        var listed = prices.ToList();
        var last = listed.Count == 0 ? null : listed[^1].GetValueOrDefault("id") as string;

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["data"] = listed,
            ["meta"] = new Dictionary<string, object?>
            {
                ["request_id"] = "req_fake_stub",
                ["pagination"] = new Dictionary<string, object?>
                {
                    ["per_page"] = 50,
                    ["next"] = next ?? $"https://sandbox-api.paddle.com/prices?after={last}",
                    ["has_more"] = hasMore,
                    ["estimated_total"] = listed.Count
                }
            }
        }, s_json);
    }

    /// <summary>A customer as Paddle answers the one it created.</summary>
    public static string Customer(string id, string email) => Data(CustomerEntity(id, email));

    /// <summary>The customers Paddle lists for an email: one, or none.</summary>
    public static string Customers(params (string Id, string Email)[] found) => JsonSerializer.Serialize(
        new Dictionary<string, object?>
        {
            ["data"] = found.Select(customer => CustomerEntity(customer.Id, customer.Email)).ToList(),
            ["meta"] = new Dictionary<string, object?>
            {
                ["request_id"] = "req_fake_stub",
                ["pagination"] = new Dictionary<string, object?>
                {
                    ["per_page"] = 50,
                    ["has_more"] = false,
                    ["estimated_total"] = found.Length
                }
            }
        }, s_json);

    /// <summary>An error as Paddle answers it: its type, its code and a sentence about it.</summary>
    public static string Error(string code, string type = "request_error") => JsonSerializer.Serialize(
        new Dictionary<string, object?>
        {
            ["error"] = new Dictionary<string, object?>
            {
                ["type"] = type,
                ["code"] = code,
                ["detail"] = "A sentence about the error, which the package never reads.",
                ["documentation_url"] = $"https://developer.paddle.com/errors/{code}"
            },
            ["meta"] = new Dictionary<string, object?> { ["request_id"] = "req_fake_stub" }
        }, s_json);

    // An event's custom data: the reference and the proof it carries back from its checkout, each under the name
    // the provider was registered with, and Paddle's null when it carries neither.
    private Dictionary<string, string>? CustomData(string? reference, string? proof)
    {
        if (reference is null && proof is null)
        {
            return null;
        }

        var custom = new Dictionary<string, string>();

        if (reference is not null)
        {
            custom[ProofOptions.ReferenceField] = reference;
        }

        if (proof is not null)
        {
            custom[ProofOptions.ProofField] = proof;
        }

        return custom;
    }

    // One of a portal session's links to a subscription, as Paddle writes it: the page, the subscription, the token.
    private static string PortalLink(string action, string subscriptionId) =>
        $"{PortalUrl}?action={action}&subscription_id={Uri.EscapeDataString(subscriptionId)}&token={PortalToken}";

    private static string Data(object? data) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["data"] = data,
        ["meta"] = new Dictionary<string, object?> { ["request_id"] = "req_fake_stub" }
    }, s_json);

    private static Dictionary<string, object?> CustomerEntity(string id, string email) => new()
    {
        ["id"] = id,
        ["status"] = "active",
        ["name"] = null,
        ["email"] = email,
        ["locale"] = "en"
    };

    private ServiceProvider Services(Dictionary<string, string?>? settings, PaddleRegistrationOptions? options)
    {
        ProofOptions = options?.ReferenceProof ?? ReferenceProofOptions.Default;

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        services.AddPaddleBilling(PaddleSettings.Reader(settings ?? PaddleSettings.Valid()), PaddleSettings.Prefix,
            options);
        services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => Transport);

        var built = services.BuildServiceProvider();
        _services.Add(built);
        Prices = built.GetRequiredService<PaddleOptions>().Prices;

        return built;
    }

    // Called for every request, before Handler answers it: records the call of the operation it belongs to and, when
    // the kit queued an answer for that operation, queues Paddle's form of it on Handler for this very request.
    private void Route(HttpMethod method, Uri address, string? body)
    {
        var path = address.AbsolutePath;
        var query = HttpUtility.ParseQueryString(address.Query);
        var sent = Json(body);

        lock (_gate)
        {
            if (OperationOf(method, path) is not { } operation)
            {
                return;
            }

            _calls.Add(Call(operation, method, path, query["email"], sent));

            if (_answers.TryGetValue(operation, out var queue) && queue.Count > 0)
            {
                Serve(operation, queue, method, path, query["email"], query["id"], sent);
            }
        }
    }

    // The operation a request serves, by its method and the shape of its path. Finding or creating a customer is part
    // of starting a checkout (FR-CK-21). A change of one transaction, whatever its id, is a cancel of a checkout. A
    // read of one is the read a cancel starts with while the kit's answer for a cancel waits, which the kit queues
    // just before it cancels; otherwise it is a read of a checkout's state. A read of one subscription and the
    // request that replaces its items are made by a plan change and by a quantity change alike: they are the
    // quantity change's while the kit's answer for one waits, and a plan change's otherwise. The read of whether a
    // subscription is canceled is that same read, and is told apart the same way: it is the state's while the kit's
    // answer for a quantity change does not wait and its own does. A cancellation of a subscription has an address
    // of its own, and so has the creation of a customer's portal session, under that customer's id: the list of
    // customers itself is a checkout's. A listing of prices is a read of the prices, whatever its query asks for.
    private ProviderOperations? OperationOf(HttpMethod method, string path) => (method.Method, path) switch
    {
        ("POST", TransactionsPath) => ProviderOperations.CreateCheckout,
        ("GET" or "POST", CustomersPath) => ProviderOperations.CreateCheckout,
        ("PATCH", _) when TransactionIdIn(path) is not null => ProviderOperations.CancelCheckout,
        ("GET", _) when TransactionIdIn(path) is not null => Waits(ProviderOperations.CancelCheckout)
            ? ProviderOperations.CancelCheckout
            : ProviderOperations.GetCheckoutState,
        ("GET" or "PATCH", _) when SubscriptionIdIn(path) is not null && Waits(ProviderOperations.ChangeQuantity) =>
            ProviderOperations.ChangeQuantity,
        ("GET", _) when SubscriptionIdIn(path) is not null && Waits(ProviderOperations.GetSubscriptionState) =>
            ProviderOperations.GetSubscriptionState,
        ("GET" or "PATCH", _) when SubscriptionIdIn(path) is not null => ProviderOperations.ChangePlan,
        ("POST", _) when CancellationIdIn(path) is not null => ProviderOperations.CancelSubscription,
        ("POST", _) when PortalCustomerIdIn(path) is not null => ProviderOperations.CreatePortalSession,
        ("GET", PricesPath) => ProviderOperations.GetPrices,
        _ => null
    };

    // Whether an answer the kit queued for an operation has not been used up yet.
    private bool Waits(ProviderOperations operation) =>
        _answers.TryGetValue(operation, out var queue) && queue.Count > 0;

    // The id a path of one transaction names (/transactions/{id}), as the request wrote it before escaping it; null
    // for any other path.
    private static string? TransactionIdIn(string path) => IdIn(path, TransactionsPath);

    // The id a path of one subscription names (/subscriptions/{id}); null for any other path.
    private static string? SubscriptionIdIn(string path) => IdIn(path, SubscriptionsPath);

    // The id of the subscription a path cancels (/subscriptions/{id}/cancel); null for any other path.
    private static string? CancellationIdIn(string path) => path.EndsWith(CancelSegment, StringComparison.Ordinal)
        ? SubscriptionIdIn(path[..^CancelSegment.Length])
        : null;

    // The id of the customer a path creates a portal session for (/customers/{id}/portal-sessions); null for any
    // other path.
    private static string? PortalCustomerIdIn(string path) =>
        path.EndsWith(PortalSessionsSegment, StringComparison.Ordinal)
            ? IdIn(path[..^PortalSessionsSegment.Length], CustomersPath)
            : null;

    // The id a path names as the one segment under a collection, as the request wrote it before escaping it.
    private static string? IdIn(string path, string collection) =>
        path.StartsWith($"{collection}/", StringComparison.Ordinal) &&
        path[(collection.Length + 1)..] is { Length: > 0 } id && !id.Contains('/')
            ? Uri.UnescapeDataString(id)
            : null;

    // What Paddle's API saw of a call, in the kit's terms. Paddle takes a checkout's email in the requests that find
    // or create the customer, so the transaction's call reports the email of the customer it names. A cancellation
    // of a subscription reports when the request asked it to take effect.
    private StubCall Call(ProviderOperations operation, HttpMethod method, string path, string? emailAsked,
        JsonElement sent)
    {
        var customData = Member(sent, "custom_data");
        var email = path == CustomersPath
            ? method == HttpMethod.Get ? emailAsked : Text(sent, "email")
            : _customers.FirstOrDefault(customer => customer.Value == Text(sent, "customer_id")).Key;

        return new StubCall(operation)
        {
            CustomerEmail = email,
            CancellationTiming = operation == ProviderOperations.CancelSubscription ? TimingIn(sent) : null,
            Reference = Text(customData, ProofOptions.ReferenceField),
            Proof = Text(customData, ProofOptions.ProofField)
        };
    }

    // When a request to cancel a subscription asks the cancellation to take effect, as Paddle's API takes it in
    // effective_from; null when the request says neither of Paddle's two words for it.
    private static SubscriptionCancellationTimings? TimingIn(JsonElement sent) => Text(sent, "effective_from") switch
    {
        "immediately" => SubscriptionCancellationTimings.Immediately,
        "next_billing_period" => SubscriptionCancellationTimings.AtPeriodEnd,
        _ => null
    };

    // Queues Paddle's form of the kit's answer for the request that just arrived. A failure answers the first request
    // the operation makes; Ok answers every one of them, and is used up by the request that ends the operation: the
    // transaction's creation for a checkout, which may look for its customer first; the one read for a state; for a
    // cancel, the request that cancels, or the read before it when that read reports a transaction Paddle does not
    // cancel, which no request follows; for a plan change or a quantity change, the request that replaces the
    // items, after the read; the one request of a subscription's cancellation; the one read of whether a
    // subscription is canceled; the one request that creates a portal session; and, for a read of the prices, the
    // listing after which every price id of the stub's map has been asked for, in that request or in those before
    // it, or a listing that asks for all of them by naming none.
    private void Serve(ProviderOperations operation, Queue<StubAnswer> queue, HttpMethod method, string path,
        string? emailAsked, string? idsAsked, JsonElement sent)
    {
        var answer = queue.Peek();
        var asked = idsAsked?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var ends = operation switch
        {
            ProviderOperations.CreateCheckout => path == TransactionsPath,
            ProviderOperations.CancelCheckout => method == HttpMethod.Patch || !Cancelable(StatusOf(answer)),
            ProviderOperations.ChangePlan or ProviderOperations.ChangeQuantity => method == HttpMethod.Patch,
            ProviderOperations.GetPrices => EveryPriceIsAsked(asked),
            _ => true
        };

        if (ends || answer.Kind is not (StubAnswerKinds.Ok or StubAnswerKinds.Status))
        {
            queue.Dequeue();

            if (operation == ProviderOperations.GetPrices)
            {
                _pricesAsked.Clear();
            }
        }

        switch (answer.Kind)
        {
            case StubAnswerKinds.Timeout:
                Handler.AnswerTimeout(method, path);
                break;
            case StubAnswerKinds.NetworkFailure:
                Handler.AnswerNetworkFailure(method, path);
                break;
            case StubAnswerKinds.ClientError:
                Handler.Answer(method, path, HttpStatusCode.BadRequest, Error(answer.ErrorCode!));
                break;
            case StubAnswerKinds.ServerError:
                Handler.Answer(method, path, HttpStatusCode.InternalServerError, Error("internal_error", "api_error"));
                break;
            case StubAnswerKinds.NotWhatWasAsked when operation == ProviderOperations.CancelSubscription:
                // A cancellation asks for nothing back, so no JSON is short of what it asked: the 2xx it cannot read
                // is one that is not Paddle's answer at all.
                Handler.Answer(method, path, HttpStatusCode.OK, "<html><body>Not Paddle's answer.</body></html>",
                    "text/html");
                break;
            case StubAnswerKinds.NotWhatWasAsked:
                Handler.Answer(method, path, HttpStatusCode.OK, Data(null));
                break;
            default:
                if (operation is ProviderOperations.ChangePlan or ProviderOperations.ChangeQuantity)
                {
                    Subscribe(method, path, answer.RawStatus ?? "active", sent);
                }
                else if (operation == ProviderOperations.CancelSubscription)
                {
                    // Paddle cancels at the end of the billing period unless it is asked to at once.
                    Handler.Answer(method, path, HttpStatusCode.OK, CanceledSubscription(CancellationIdIn(path)!,
                        TimingIn(sent) != SubscriptionCancellationTimings.Immediately));
                }
                else if (operation == ProviderOperations.GetSubscriptionState)
                {
                    Stand(method, path, answer);
                }
                else if (operation == ProviderOperations.CreatePortalSession)
                {
                    Open(method, path, sent);
                }
                else if (operation == ProviderOperations.GetPrices)
                {
                    List(method, path, asked);
                }
                else if (method == HttpMethod.Get && operation != ProviderOperations.CreateCheckout)
                {
                    Report(method, path, StatusOf(answer));
                }
                else if (operation == ProviderOperations.CancelCheckout)
                {
                    Report(method, path, "canceled");
                }
                else
                {
                    Accept(method, path, emailAsked, sent);
                }

                break;
        }
    }

    // The status of the transaction the kit's answer is about, written exactly as given, whether Paddle documents it
    // or not. An Ok answer gives no status: the transaction is as it was created.
    private static string StatusOf(StubAnswer answer) => answer.RawStatus ?? "draft";

    // The statuses Paddle cancels a transaction in when asked to set its status.
    private static bool Cancelable(string status) => status is "draft" or "ready";

    // Paddle answering with a transaction: the one the path names, in a status. A read reports the status the kit
    // gave; the request that cancels is accepted, and answers the transaction canceled.
    private void Report(HttpMethod method, string path, string status) =>
        Handler.Answer(method, path, HttpStatusCode.OK, Transaction(TransactionIdIn(path)!, status));

    // Paddle answering with a subscription: the one the path names, in a status. A read reports one item of the
    // stub's own, since the kit names none; the request that replaces the items is accepted, and answers the
    // subscription with the item it sent.
    private void Subscribe(HttpMethod method, string path, string status, JsonElement sent)
    {
        var replaced = Member(sent, "items") is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() > 0
            ? items[0]
            : default;
        var priceId = Text(replaced, "price_id") ?? SubscriptionPriceId;
        var quantity = Member(replaced, "quantity") is { ValueKind: JsonValueKind.Number } seats
            ? seats.GetInt32()
            : SubscriptionQuantity;

        Handler.Answer(method, path, HttpStatusCode.OK,
            Subscription(SubscriptionIdIn(path)!, priceId, quantity, status));
    }

    // Paddle answering the read of whether a subscription is canceled: the subscription the path names, in the status
    // the kit gave, written exactly as given, whether Paddle documents it or not, and active when the kit's answer
    // gives none; with one item of the stub's own, since the kit names none; and, when the kit says a cancellation
    // is scheduled, with Paddle's scheduled change for it, the billing period ending then.
    private void Stand(HttpMethod method, string path, StubAnswer answer)
    {
        var status = answer.RawStatus ?? "active";
        var cancelsAt = answer.CancelsAt is { } scheduled ? PaddleEvents.Time(scheduled) : null;

        // Paddle writes no billing period for a subscription that is paused or canceled.
        var periodEndsAt = cancelsAt ?? (status is "paused" or "canceled" ? null : PaddleEvents.PeriodEndsAt);

        Handler.Answer(method, path, HttpStatusCode.OK, Data(PaddleEvents.SubscriptionData(
            SubscriptionIdIn(path)!,
            status,
            items: [PaddleEvents.SubscriptionItem(SubscriptionPriceId, SubscriptionQuantity, null)],
            periodEndsAt: periodEndsAt,
            scheduledAction: cancelsAt is null ? null : "cancel",
            scheduledAt: cancelsAt)));
    }

    // Paddle creating a customer portal session: one of the customer the path names, with the general overview
    // address and the links of each subscription the request named, which is none when the kit asks.
    private void Open(HttpMethod method, string path, JsonElement sent)
    {
        var named = Member(sent, "subscription_ids") is { ValueKind: JsonValueKind.Array } ids
            ? ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!)
            : [];

        Handler.Answer(method, path, HttpStatusCode.Created,
            PortalSession(PortalCustomerIdIn(path)!, named, id: $"cpls_fake_stub_{++_made:D4}"));
    }

    // Whether, with the ids a listing asks for, every price id of the stub's map has been asked for under the answer
    // that waits. A listing that names no id asks for every price there is.
    private bool EveryPriceIsAsked(string[]? asked)
    {
        if (asked is null)
        {
            return true;
        }

        _pricesAsked.UnionWith(asked);

        return Prices.ProviderIds.All(_pricesAsked.Contains);
    }

    // Paddle listing prices: one page, the last, with each price the stub's map holds that the request asks for, or
    // every one of them when it names none, in the stub's amount and currency; a plan's with its billing cycle, a
    // one-off product's with none.
    private void List(HttpMethod method, string path, string[]? asked)
    {
        var listed = Prices.ProviderIds
            .Where(id => asked is null || asked.Contains(id))
            .Select(id => PriceEntity(id, interval: Prices.Find(id)!.Cycle switch
            {
                BillingCycles.Monthly => "month",
                BillingCycles.Yearly => "year",
                _ => null
            }));

        Handler.Answer(method, path, HttpStatusCode.OK, PricePage(listed));
    }

    // Paddle accepting a request of a checkout: the customer with the email asked, if the stub has one; a new
    // customer, or a conflict when the email is taken; and the transaction, opening on the address the request gave.
    private void Accept(HttpMethod method, string path, string? emailAsked, JsonElement sent)
    {
        if (path == TransactionsPath)
        {
            Handler.Answer(method, path, HttpStatusCode.Created, Transaction($"txn_fake_stub_{++_made:D4}",
                customerId: Text(sent, "customer_id"),
                checkoutUrl: Text(Member(sent, "checkout"), "url") ?? PaddleSettings.CheckoutUrl));

            return;
        }

        if (method == HttpMethod.Get)
        {
            Handler.Answer(method, path, HttpStatusCode.OK,
                emailAsked is not null && _customers.TryGetValue(emailAsked, out var id)
                    ? Customers((id, emailAsked))
                    : Customers());

            return;
        }

        var email = Text(sent, "email") ?? "";

        if (_customers.ContainsKey(email))
        {
            Handler.Answer(method, path, HttpStatusCode.Conflict, Error(CustomerAlreadyExists));

            return;
        }

        _customers[email] = $"ctm_fake_stub_{++_made:D4}";
        Handler.Answer(method, path, HttpStatusCode.Created, Customer(_customers[email], email));
    }

    private static JsonElement Json(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement element, string name) =>
        Member(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    // In front of Handler: it shows the stub each request before Handler answers it.
    private sealed class Router(PaddleStub stub) : DelegatingHandler(stub.Handler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            stub.Route(request.Method, request.RequestUri!, body);

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
