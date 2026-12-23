# Design brief: Pulsar portal redesign

Status: **draft, awaiting sign-off** · Written 2026-12-23 · Sponsor and approver: Christopher Huss

Items marked *proposed* are suggestions to confirm, not agreed facts.

## 1. Overview

Redesign the Pulsar web portal so an operator can see what is broken, understand it and act on it with less navigation.
The portal is the full operator surface for Pulsar (`docs/roadmap.md`, section 5). It has to serve 10 to 50 sites, and
Phase 1 will add more to it: a geographic site map, new-device alerts and remote access.

## 2. Problem

The portal grew one feature at a time. Each page works, but the pages follow the data model and not the operator's task.

| What happens today | Consequence |
|---|---|
| The dashboard shows counts and site tiles, but does not name what is down | The operator opens a site, then a device, to learn what the problem is |
| Incidents are on their own page and do not link to the device | Acknowledging a problem and investigating it are separate trips |
| Dashboard and Sites are two lists of the same sites | Two places to look, with different information |
| Pending agents is a permanent menu item | It takes up the menu while it is usually empty |
| Add and edit forms sit above the lists on the site and device pages | Setup controls come before status every day, though they are used rarely |
| No page shows how a site has behaved over the last day | A site that recovered an hour ago looks the same as one that never failed |

**Evidence.** These come from reading the portal's code and from the request for a more streamlined interface. No
operators have been interviewed or observed, and there is no usage data. Section 8 covers how to close that gap.

## 3. Audience

| | Who | Needs | Role in the app |
|---|---|---|---|
| Primary | Operator responding to a problem | What is down, where, since when, and whether it is the line, the agent or a device | `Nms.Operator` |
| Primary | Administrator setting up sites, alerts and credentials | One predictable place for settings, with shared and per-site values told apart | `Nms.Admin` |
| Secondary | Colleague checking status | A read-only answer to "is this site OK?" | `Nms.Viewer` |

Design for the operator first when needs conflict. Customers are a future audience (Phase 2) and are not designed for here.

## 4. Goals and success criteria

**Goal:** from the first screen, an operator can name every open problem and act on it.

| Measure | Today | Target (*proposed*) |
|---|---|---|
| Page changes from the first screen to the readings of a failing device | 2 | 1 |
| Page changes from the first screen to acknowledging a problem | 1 | 0 |
| Top-level menu items for an administrator | 6 | 3 |
| Time to say what is down, where and for how long, from a cold start | Not measured | Under 10 seconds, 4 of 5 people |
| Tasks completed without help (find a fault, acknowledge it, add a device, change an alert rule) | Not measured | 4 of 5 people on each task |
| Accessibility | Not audited | WCAG 2.1 AA; no status shown by color alone |

Also a success: people describe the home page as the place they start, and nobody loses a function they have today.

## 5. Scope

**In scope**
- Navigation, home page, site page, device details, alerts and settings
- Approving new agents, and the audit log, in their new places
- Empty, loading, error and read-only (Viewer) states
- Layouts from phone width to desktop

**Out of scope**
- iOS and Windows clients
- Customer accounts and customer-facing views
- Remote access, work orders and the geographic map; the layout only needs room for them
- A map of physical cabling, which needs LLDP and switch-port data that Pulsar does not collect yet

## 6. Constraints

- **Go-live comes first.** The redesign must not delay or destabilize the v1 gate in `docs/production-readiness.md`.
- **Technology.** Blazor Server on .NET 8, using the same public API as the other clients. No portal-only back door.
- **Permissions.** Admin, Operator and Viewer keep exactly the access they have now.
- **Live updates.** Pages keep updating on their own, without losing the operator's place or selection.
- **Brand.** Galactic design system: IBM Plex, cyan for actions on dark. It has no approved success or warning color,
  so those need a brand decision.
- **Original work.** Auvik and UniFi are references for ideas. Their layouts, artwork and branding are not copied.
- **Privacy.** This repository is public: no real customer names, addresses or network details in designs or screenshots.

**API work the design depends on**

| Need | State |
|---|---|
| 24-hour status summary per site and per device | New endpoint. History exists per check only |
| Open problems, acknowledge, agent approval, readings | Exist |

## 7. Context and inputs

- **Current portal:** `src/Nms.Portal`
- **Plans and limits:** `docs/roadmap.md`, `docs/production-readiness.md`, `docs/architecture.md`
- **Auvik:** problems listed first, one switcher that sets which site you are looking at, a map as navigation
- **UniFi Site Manager:** narrow icon rail, a 24-hour status bar per site, compact site overview
- **Earlier work:** a clickable prototype, "Pulsar portal redesign" (2026-12-23), with five screens and sample data. Treat
  it as one proposed answer to this brief. It has not been tested with users or approved.

**Corrections the prototype needs.** It shows three things Pulsar cannot do today. Remove them, or agree to build them:

| Prototype shows | Pulsar today |
|---|---|
| A recurring maintenance window ("First Sunday") | One-time windows only, with a start and an end |
| An alert rule that waits 2 minutes before sending | Rules have a cooldown between messages, not a delay. Delay comes from each check's failure count |
| One alert rule sending to several channels | One channel per rule |

## 8. Deliverables and milestones

No dates are set. Durations depend on who is available for review and testing.

| # | Milestone | Output | Review |
|---|---|---|---|
| 1 | Brief agreed | This document, signed off | Sponsor |
| 2 | Design checked with users | Corrected prototype, tried by 3 to 5 operators or administrators on the tasks in section 4 | Sponsor decides on changes |
| 3 | Design complete | All states, phone width, accessibility check | Sponsor |
| 4 | First release | Menu, home page, site page with device panel, status summary endpoint | Dev environment, then sponsor |
| 5 | Second release | Alerts and Settings; old pages removed | Same |

Each release keeps the old addresses working, so existing links and bookmarks still open the right page.

## 9. Decisions needed

1. **Timing:** start building before go-live, or after? **Decided 2026-12-23: build now.** Release 1 is built and not yet deployed; go-live work keeps priority.
2. **Theme:** dark only, or also light? The current portal follows the system theme. *Proposed: keep both.*
3. **Status colors:** approve a success and a warning color for the brand.
4. **Test participants:** who are the 3 to 5 people?
5. **Success targets:** accept or change the numbers in section 4.

## Sign-off

| Name | Role | Decision | Date |
|---|---|---|---|
| Christopher Huss | Sponsor | | |
