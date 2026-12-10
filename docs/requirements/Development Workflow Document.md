# Development Workflow Document — ArturRios.Billing.Paddle

## 1. Purpose

This document defines **how a use case moves from backlog to merged** — the branch, the issue status
transitions, the testing gate, and the pull request. It is the standard every contributor (human or
agent) follows so that each use case in the
[Use Case Specification Document](Use%20Case%20Specification%20Document.md) is delivered the same
way. It is the normative form of the approved [Workflow](../initial/Workflow.md); where the two could
differ, that document wins.

It complements the [Testing Specification Document](Testing%20Specification%20Document.md), which
defines *how* the tests themselves are written; this document defines *when* they happen in the
delivery flow.

> **One use case = one branch = one issue = one pull request.**

The repository lives on Forgejo at `git.techcraftsmen.net/artur-rios/dotnet-billing-paddle`, with a
read-only mirror on GitHub. Issues, milestones and pull requests are on Forgejo. `develop` and `main`
are protected: work reaches them only through pull requests.

### 1.1 Order within the family

This repository starts once `ArturRios.Billing` and `ArturRios.Billing.Testing` have versions it can
reference. It is a port: Heimdall's Paddle behaviour is kept while porting, and changes to it come in
their own later pull requests. Only the billing libraries are worked on here; moving Heimdall onto the
package happens in Heimdall's own repository and session.

## 2. Workflow at a glance

```mermaid
flowchart TD
    A["Pick a use case<br/>(issue in Todo)"] --> P["Load specs, refine design and plan"]
    P --> P1{Plan approved?}
    P1 -->|No| P
    P1 -->|Yes| B["Create branch from develop<br/>feature/uc-##-use-case-name"]
    B --> C["Move issue → In Progress"]
    C --> D["Implement, test first"]
    D --> D1{Approved for Testing?}
    D1 -->|No| D
    D1 -->|Yes| E["Move issue → Testing"]
    E --> F["Complete the tests"]
    F --> G["Run tests"]
    G --> H{All pass?}
    H -->|No| I["Fix code / tests"]
    I --> G
    H -->|Yes| H1{Approved to open PR?}
    H1 -->|Yes| J["Open pull request into develop"]
    J --> K["Human review"]
    K --> L{Approved?}
    L -->|Changes requested| I
    L -->|Yes| M["Human merge to develop<br/>delete branch"]
    M --> M1{Approved to close?}
    M1 -->|Yes| N["Move issue → Done and close it"]
```

Every diamond marked *approved* is a stage boundary where the implementer stops, summarizes what the
stage completed, and waits for an explicit go-ahead. The only status change made without asking is
`Todo → In Progress`, right after the branch is created.

## 3. Issue status lifecycle

| Order | Status | Set when |
| --- | --- | --- |
| 1 | **Todo** | The use case has not been started (default). |
| 2 | **In Progress** | A branch has been created and implementation has begun. Set without asking. |
| 3 | **Testing** | Implementation is finished and approved; tests are being completed, run, and fixed until green. |
| 4 | **Done** | The pull request has been reviewed and merged; the issue is then **closed**. |

An issue only ever moves **forward** during normal flow. If review requests changes, work continues
on the same branch (still linked to the same issue) until tests pass again and the pull request is
re-reviewed.

## 4. Step-by-step

### Step 1 — Load the specifications and refine the design

Read the target use case in the
[Use Case Specification Document](Use%20Case%20Specification%20Document.md), its `FR-xx`
requirements in the [System Requirements Document](System%20Requirements%20Document.md), this
document, the [Testing Specification Document](Testing%20Specification%20Document.md) and the
[Technology Stack Document](Technology%20Stack%20Document.md). Turn them into a concrete design for
the codebase — types, members, and how each `AF-xx` maps to a billing result or a reading — grounded
in the repository's patterns and in Heimdall's Paddle project it is ported from, and a written,
test-first implementation plan. **Present both and wait for approval before writing code.**

### Step 2 — Branch from `develop`

Every use case is implemented on its own branch, created from an up-to-date `develop`:

```bash
git switch develop
git pull
git switch -c feature/uc-02-start-a-checkout
```

**Branch naming pattern:**

```
feature/uc-##-use-case-name
```

`##` is the zero-padded use case number; `use-case-name` is its name in lower-case kebab-case.

| Use case | Branch |
| --- | --- |
| UC-01: Register the provider | `feature/uc-01-register-the-provider` |
| UC-02: Start a checkout | `feature/uc-02-start-a-checkout` |
| UC-03: Read a checkout's state | `feature/uc-03-read-a-checkouts-state` |
| UC-04: Cancel a checkout | `feature/uc-04-cancel-a-checkout` |
| UC-05: Change a subscription's plan | `feature/uc-05-change-a-subscriptions-plan` |
| UC-06: Change a subscription's quantity | `feature/uc-06-change-a-subscriptions-quantity` |
| UC-07: Cancel a subscription | `feature/uc-07-cancel-a-subscription` |
| UC-08: Read whether a subscription is canceled | `feature/uc-08-read-whether-a-subscription-is-canceled` |
| UC-09: Open the customer portal | `feature/uc-09-open-the-customer-portal` |
| UC-10: Read prices | `feature/uc-10-read-prices` |
| UC-11: Read a webhook | `feature/uc-11-read-a-webhook` |

### Step 3 — Move the issue to **In Progress**

As soon as the branch exists and work starts, set the issue's status to **In Progress**. This is the
one transition made without asking.

### Step 4 — Implement

Implement per the specification — the main flow and every alternative flow — and the
[Technology Stack Document](Technology%20Stack%20Document.md). Write the failing test first, then the
code. All commits go on the branch, in lowercase Conventional Commits. When the implementation is
code-complete, **stop and ask** before advancing.

### Step 5 — Move the issue to **Testing**

After approval, set the issue's status to **Testing**. This signals that the work is code-complete and
the testing gate is now in progress.

### Step 6 — Test until green

Following the [Testing Specification Document](Testing%20Specification%20Document.md):

1. Complete the tests for the main flow and each applicable `AF-xx` alternative flow.
2. **Run the tests** (`dotnet test src/ArturRios.Billing.Paddle.sln`).
3. **Fix** any failures — in the implementation or the tests.
4. **Re-run**, and repeat until every test passes.

A use case does not leave the Testing stage until the full suite is green. Report the passing results
and **stop and ask** before opening the pull request.

### Step 7 — Open a pull request

After approval, push the branch and open a pull request from `feature/uc-##-…` into `develop`. The
description references the use case and its issue (`Closes #<issue-number>`), and the change is added
to `CHANGELOG.md` under `[Unreleased]`.

### Step 8 — Human review and merge

- The pull request is **reviewed by a human**. Requested changes are addressed on the same branch
  (back to Step 6 whenever code changes, so the suite stays green).
- Once approved, and once Jenkins' checks are green, a human **merges the pull request**.
- The **branch is deleted** after the merge.

> Review and merge are **human actions**. An agent may prepare and push the pull request, but must not
> self-approve, merge it, or delete the branch.

### Step 9 — Close the issue

After the merge, **ask** before finishing, then set the issue's status to **Done** and **close** it.

### Step 10 — Releases

Releases are the owner's call and follow `CONTRIBUTING.md`: a CHANGELOG pull request into `develop`,
then `release/x.y.z` into `main`, and the owner's annotated version tag on the merge commit, which
publishes the package to nuget.org. A release is confirmed when its version is listed on nuget.org.

## 5. Definition of Done

A use case is done only when **all** of the following hold:

- [ ] Implemented on a `feature/uc-##-use-case-name` branch created from `develop`.
- [ ] Main flow and every alternative flow from the specification are implemented.
- [ ] Tests cover it per the Testing Specification.
- [ ] The full test suite passes.
- [ ] `CHANGELOG.md` has the change under `[Unreleased]`.
- [ ] A pull request was reviewed by a human and merged.
- [ ] The branch was deleted.
- [ ] The issue is in **Done** and closed.

## 6. References

- [Workflow](../initial/Workflow.md) — the approved operational form of this process.
- [Use Case Specification Document](Use%20Case%20Specification%20Document.md) — the use case definitions and their flows.
- [Testing Specification Document](Testing%20Specification%20Document.md) — how the tests are written.
- [System Requirements Document](System%20Requirements%20Document.md) — functional/non-functional requirements.
- [Technology Stack Document](Technology%20Stack%20Document.md) — technologies and versions used.
