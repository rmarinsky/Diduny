@testable import Diduny
import Foundation
import Testing

@MainActor
struct BillingServiceTests {
    @Test("A checkout for an account without email asks for one instead of failing")
    func checkoutNeedsEmail() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            (Data(#"{"error":"email_required"}"#.utf8), HTTPURLResponse(url: request.url!, statusCode: 409, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.checkout(.monthly) == nil)
        #expect(service.needsEmail)
        #expect(service.errorMessage == nil)
        service.emailAdded()
        #expect(!service.needsEmail)
        _ = await service.checkout(.monthly)
        #expect(service.needsEmail, "A new refusal asks again")
    }

    @Test("Annual comparison still purchases Support monthly from either action")
    func normalizedSupportSelection() throws {
        let state = try JSONDecoder().decode(BillingState.self, from: Data(#"{"plan":"free","status":"free","cancelAtPeriodEnd":false,"plans":[]}"#.utf8))
        let flow = BillingOfferNavigation()
        flow.interval = .yearly
        flow.product = .support
        let selected = flow.purchaseSelection(state)
        #expect(selected.product == .support)
        #expect(selected.interval == .monthly)
        #expect(selected.paymentMode == .recurring)
    }

    @Test("Both onboarding actions compare plans before continuing to setup")
    func sharedOfferNavigation() {
        let flow = BillingOfferNavigation()
        #expect(flow.primaryAction == .compare)
        flow.comparePlans()
        #expect(flow.showsPlans)
        #expect(flow.primaryAction == .continueFree)
        flow.reviewing = true
        #expect(flow.primaryAction == .checkout)
    }

    @Test("Changing a pending plan first abandons its unpaid checkout on the server")
    func abandonCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            #expect(request.url?.path == "/api/v1/billing/abandon")
            #expect(request.httpMethod == "POST")
            return (Data(#"{"plan":"free","status":"free","cancelAtPeriodEnd":false,"plans":[]}"#.utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.abandonCheckout())
        #expect(service.state?.pendingOrderReference == nil)
    }

    @Test("Website billing links preserve supported plans and reject invalid purchases")
    func websiteSelection() throws {
        let support =
            try BillingSelection(url: #require(URL(string: "diduny://billing?product=support&interval=monthly")))
        #expect(support?.product == .support)
        #expect(support?.interval == .monthly)
        #expect(try BillingSelection(url: #require(URL(string: "diduny://billing?product=support&interval=yearly"))) ==
            nil)
        #expect(try BillingSelection(url: #require(URL(string: "diduny://billing?product=lifetime&interval=yearly"))) ==
            nil)
        #expect(try BillingSelection(url: #require(URL(string: "https://billing?product=pro&interval=yearly"))) == nil)
        let annual =
            try BillingSelection(
                url: #require(URL(string: "diduny://billing?product=pro&interval=yearly&mode=one_time"))
            )
        #expect(annual?.paymentMode == .oneTime)
    }

    @Test("Support checkout sends its product and never a client price")
    func supportCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            let body = try JSONDecoder().decode([String: String].self, from: request.httpBody ?? Data())
            #expect(body["product"] == "support")
            #expect(body["language"] == "EN")
            #expect(body["billingInterval"] == "monthly")
            #expect(body["amount"] == nil)
            return (Data(#"{"paymentUrl":"https://proxy.example/billing/checkout/support"}"#.utf8),
                    HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.checkout(.monthly, product: .support) != nil)
    }

    @Test("One-time annual checkout explicitly opts out of renewal")
    func oneTimeCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            let body = try JSONDecoder().decode([String: String].self, from: request.httpBody ?? Data())
            #expect(body["billingInterval"] == "yearly")
            #expect(body["paymentMode"] == "one_time")
            return (Data(#"{"paymentUrl":"https://proxy.example/billing/checkout/once"}"#.utf8),
                    HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.checkout(.yearly, paymentMode: .oneTime) != nil)
    }

    @Test("Annual checkout sends the yearly interval and uses the server payment URL")
    func annualCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            #expect(request.url?.path == "/api/v1/billing/checkout")
            #expect(request.httpMethod == "POST")
            let body = try JSONDecoder().decode([String: String].self, from: request.httpBody ?? Data())
            #expect(body["billingInterval"] == "yearly")
            #expect(body["language"] == "EN")
            return (Data(#"{"paymentUrl":"https://proxy.example/billing/checkout/test"}"#.utf8),
                    HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        let url = await service.checkout(.yearly)
        #expect(url?.absoluteString == "https://proxy.example/billing/checkout/test")
        #expect(service.errorMessage == nil)
    }

    @Test("Checkout rejects an unexpected payment host")
    func rejectsUntrustedCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            (Data(#"{"paymentUrl":"https://untrusted.example/payment"}"#.utf8),
             HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.checkout(.yearly) == nil)
        #expect(service.errorMessage != nil)
        #expect(!service.isLoading)
    }

    @Test("Annual catalog charges ten months for twelve months of access")
    func annualCatalog() throws {
        let plans = try JSONDecoder().decode(
            [BillingPlan].self,
            from: Data(#"[{"billingInterval":"monthly","amount":150,"currency":"UAH","productName":"Pro"},{"billingInterval":"yearly","amount":1500,"currency":"UAH","productName":"Pro yearly"}]"#
                .utf8)
        )
        #expect(plans[1].amount == plans[0].amount * 10)
        #expect(plans[1].billingInterval == .yearly)
    }

    @Test("Changing account resets loading without accepting the old account response")
    func accountChangeDuringRefresh() async throws {
        var pending: CheckedContinuation<(Data, HTTPURLResponse), Error>?
        let service = BillingService(baseURL: { "https://proxy.example" }) { _ in
            try await withCheckedThrowingContinuation { pending = $0 }
        }
        let task = Task { await service.refresh() }
        while pending == nil {
            await Task.yield()
        }
        service.reset()
        #expect(!service.isLoading)
        let url = try #require(URL(string: "https://proxy.example"))
        let response = try #require(HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil))
        pending?.resume(returning: (
            Data(#"{"plan":"pro","status":"active","cancelAtPeriodEnd":false,"plans":[]}"#.utf8), response
        ))
        await task.value
        #expect(service.state == nil)
    }

    @Test("Resuming a cached expired subscription accepts a fresh payment response")
    func expiredResumeCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            (Data(#"{"paymentUrl":"https://proxy.example/billing/checkout/renew"}"#.utf8),
             HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        let url = await service.setRenewal(enabled: true)
        #expect(url?.absoluteString == "https://proxy.example/billing/checkout/renew")
        #expect(service.errorMessage == nil)
    }

    @Test("Unavailable checkout has a recoverable message and disables another payment attempt")
    func unavailableCheckout() async {
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            (Data(#"{"error":"Billing is not enabled"}"#.utf8),
             HTTPURLResponse(url: request.url!, statusCode: 503, httpVersion: nil, headerFields: nil)!)
        }
        #expect(await service.checkout(.yearly) == nil)
        #expect(!service.checkoutAvailable)
        #expect(service
            .errorMessage ==
            "Payments are temporarily unavailable. Your free access is unchanged. Please try again later.")
        service.reset()
        #expect(service.checkoutAvailable)
    }

    @Test("Server checkout availability and actual annual discount control the offer")
    func checkoutAvailability() async throws {
        let data = Data(#"{"plan":"free","status":"expired","cancelAtPeriodEnd":false,"checkoutAvailable":false,"plans":[{"billingInterval":"monthly","amount":150,"currency":"UAH","productName":"Pro"},{"billingInterval":"yearly","amount":1500,"currency":"UAH","productName":"Pro yearly"}]}"#
            .utf8)
        let service = BillingService(baseURL: { "https://proxy.example" }) { request in
            (data, HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        await service.refresh()
        #expect(!service.checkoutAvailable)
        let state = try #require(service.state)
        #expect(state.hasTwoMonthsFree)
        let differentPrice = try JSONDecoder().decode(
            BillingState.self,
            from: Data(String(decoding: data, as: UTF8.self).replacingOccurrences(of: "1500", with: "1700").utf8)
        )
        #expect(!differentPrice.hasTwoMonthsFree)
    }

    @Test("Subscription policies open the public terms, refunds and privacy page")
    func publicPolicyDestination() {
        let url = BillingService.publicPolicyURL
        #expect(url.scheme == "https")
        #expect(url.host == "rmarinsky.com.ua")
        #expect(url.absoluteString == "https://rmarinsky.com.ua/en/legal/#diduny-offer")
        #expect(url.fragment == "diduny-offer")
    }

    private static let freeState = #"{"plan":"free","status":"free","cancelAtPeriodEnd":false,"plans":[]}"#
    private static let usage = #"{"isWhitelisted":false,"usedHours":1,"limitHours":2,"remainingHours":1,"usedMs":1,"limitMs":2,"remainingMs":1}"#

    private static func ok(_ request: URLRequest, _ body: String) -> (Data, HTTPURLResponse) {
        (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
    }

    @Test("Revisiting the Account screen within a minute reuses the plan; another account refetches")
    func billingStaleness() async {
        var clock = Date(timeIntervalSince1970: 1_800_000_000)
        var account = "a@example.test"
        var paths: [String] = []
        let service = BillingService(baseURL: { "https://proxy.example" }, transport: { request in
            paths.append(request.url?.path ?? "")
            return Self.ok(request, Self.freeState)
        }, account: { account }, now: { clock })

        await service.refreshIfStale()
        clock += 59
        await service.refreshIfStale()
        #expect(paths == ["/api/v1/billing/me"])

        clock += 2
        await service.refreshIfStale()
        #expect(paths.count == 2)

        account = "b@example.test"
        await service.refreshIfStale()
        #expect(paths.count == 3)

        await service.refresh() // explicit actions ignore the window
        #expect(paths.count == 4)
    }

    @Test("Usage: concurrent refreshes share one request; screens reuse a fresh result")
    func usageInFlightAndStaleness() async {
        var clock = Date(timeIntervalSince1970: 1_800_000_000)
        var requests = 0
        let service = UsageService(baseURL: { "https://proxy.example" }, account: { "a@example.test" }, transport: { request in
            requests += 1
            try await Task.sleep(for: .milliseconds(30))
            return Self.ok(request, Self.usage)
        }, now: { clock })

        async let first = service.refresh()
        async let second = service.refreshIfStale()
        let results = await (first, second)
        #expect(requests == 1)
        #expect(results.0?.usedMs == 1 && results.1?.usedMs == 1)

        clock += 30
        await service.refreshIfStale()
        #expect(requests == 1)
        clock += 31
        await service.refreshIfStale()
        #expect(requests == 2)
        await service.refresh()
        #expect(requests == 3)
    }

    @Test("Account switch: the new account never sees or joins the previous account's usage")
    func usageAccountSwitch() async {
        var account: String? = "a@example.test"
        var requests: [String?] = []
        let service = UsageService(baseURL: { "https://proxy.example" }, account: { account }, transport: { request in
            let caller = account
            requests.append(caller)
            if caller == "a@example.test" { try await Task.sleep(for: .milliseconds(50)) }
            return Self.ok(request, caller == "a@example.test" ? Self.usage : Self.usage.replacingOccurrences(of: #""usedMs":1"#, with: #""usedMs":2"#))
        })

        async let late = service.refresh() // A's slow request
        while requests.isEmpty { await Task.yield() }
        account = "b@example.test"
        #expect(service.cachedUsage == nil)
        let forB = await service.refresh()
        _ = await late
        #expect(requests == ["a@example.test", "b@example.test"]) // B did not join A's request
        #expect(forB?.usedMs == 2)
        #expect(service.cachedUsage?.usedMs == 2) // A's late response did not overwrite B's
        account = nil
        #expect(service.cachedUsage == nil)
    }

    @Test("Account switch: billing state of the previous account is hidden and its late response dropped")
    func billingAccountSwitch() async {
        var account = "a@example.test"
        let service = BillingService(baseURL: { "https://proxy.example" }, transport: { request in
            Self.ok(request, Self.freeState)
        }, account: { account })
        await service.refreshIfStale()
        #expect(service.state != nil)
        account = "b@example.test"
        #expect(service.state == nil)

        let slow = BillingService(baseURL: { "https://proxy.example" }, transport: { request in
            account = "c@example.test" // signed in as someone else while the request ran
            return Self.ok(request, Self.freeState)
        }, account: { account })
        await slow.refresh()
        #expect(slow.state == nil)
    }

    @Test("Statistics consent is read once per minute from the Account screen")
    func consentStaleness() async {
        var clock = Date(timeIntervalSince1970: 1_800_000_000)
        var requests = 0
        let service = AnalyticsService(baseURL: { "https://proxy.example" }, account: { "a@example.test" }, transport: { request in
            requests += 1
            return Self.ok(request, #"{"enabled":true,"revision":"r1"}"#)
        }, now: { clock })

        await service.refreshIfStale()
        await service.refreshIfStale()
        #expect(requests == 1)
        #expect(service.enabled)
        clock += 61
        await service.refreshIfStale()
        #expect(requests == 2)
    }

    @Test("A consent read that failed offline is retried when the network returns, at most three times")
    func consentRetriesWhenOnline() async {
        var online = false
        var requests = 0
        var waiting: [@MainActor () -> Void] = []
        let service = AnalyticsService(baseURL: { "https://proxy.example" }, account: { "a@example.test" }, transport: { request in
            requests += 1
            guard online else { throw URLError(.notConnectedToInternet) }
            return Self.ok(request, #"{"enabled":true,"revision":"r1"}"#)
        }, whenOnline: { waiting.append($0) })

        await service.refresh()
        #expect(!service.enabled)
        #expect(waiting.count == 1)

        online = true
        waiting.removeFirst()()
        while requests < 2 { await Task.yield() }
        while service.isLoading { await Task.yield() }
        #expect(service.enabled)
        #expect(waiting.isEmpty)

        var scheduled = 0
        let offline = AnalyticsService(baseURL: { "https://proxy.example" }, account: { "b@example.test" }, transport: { _ in
            throw URLError(.notConnectedToInternet)
        }, whenOnline: { _ in scheduled += 1 })
        for _ in 0 ..< 5 { await offline.refresh() }
        #expect(scheduled == AnalyticsService.maxOfflineRetries)
    }
}
