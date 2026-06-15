# mobile-app

The Orqentra Mobile Intelligence App for iOS and Android.

## Purpose

Extends organizational intelligence to executives and operations managers wherever they are. Not a stripped-down version of the web dashboard — a purpose-built mobile experience for alerts, triage, and AI queries on the go.

## Primary Screens

| Screen | Purpose |
|--------|---------|
| Daily Digest | Overnight events summary, active forecasts, one-line org health |
| Live Alert Feed | Streaming alert list, severity-colored, tap for full detail |
| Event Detail | Causal chain, severity scores, business impact, actions |
| One-Tap Assign | Assign an event to a user from a notification without opening the app |
| AI Query | Natural language question via voice or text; SSE streaming answer |
| Offline Incident History | Recent resolved incidents available without connectivity |
| Push Notification Preferences | Per-severity and per-category notification controls |

## Intelligent Notification Example

> Production risk forming — SCADA losing sync with ERP on Line 2. Similar pattern caused 4-hour shutdown in March 2025. Machine 3 vibration elevated. Recommend immediate maintenance check. Estimated impact if unaddressed: $35,000–$80,000. Tap to assign to Maintenance Team.

Notifications are AI-enriched before delivery. Raw technical alerts are never sent to mobile.

## Tech Stack

> **Not yet implemented.**

- React Native (iOS + Android from one codebase)
- Firebase Cloud Messaging (FCM) for push notifications
- Offline-first architecture with local SQLite for incident history

## Build Timing

Per `/docs/02_BUILD_ORDER.md` — built at Step 23, after the live dashboard, notification layer, and real-time infrastructure are proven.

## Status

Structure placeholder. Implementation begins at Build Step 23.
