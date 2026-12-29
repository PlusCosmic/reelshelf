# Reelshelf Domain Language

Reelshelf is a personal clip library for storing, organising, and sharing gameplay clips.

## Ubiquitous language

- **Clip**: A gameplay video saved in the library.
- **Library**: The user's browsable archive of saved clips.
- **Clip Video Status** (`ClipVideoStatus`): `awaiting_upload`, `uploaded`, `processing`, `ready`, `encode_failed`, `upload_failed`. A clip plays, shares, and is transcribed only when `ready`.
- **Bulk Upload Queue**: The review workspace for local clip files before saving them as clips (used for both single-file and multi-file uploads).
- **Game Assignment**: The selected game category for a queued file or saved clip. Inferred from filename/folder path first; a page's game is only a fallback.
- **Gaming Session**: Clips from the same game within the same 5am-to-5am gaming day (evaluated in the viewer's local timezone), grouped client-side in the library and on a clip's "Same session" view.
- **Night**: Every clip from one 5am-to-5am gaming day, whatever the game; the headings in the library's clip list. A **Gaming Session** is one game's part of a night.
- **Account**: A Reelshelf user record that owns clips, on a **Tier**. Created on first sign-in from any provider.
- **Linked Identity**: A Discord, Twitch, Google, or Apple login attached to an **Account** (at least one, at most one per provider; a provider login belongs to one account at a time).
- **Primary Identity**: The oldest **Linked Identity** on an **Account**; unlinking promotes the next-oldest.
- **Username**: The **Account**'s public name. Its owner confirms or changes a suggested one when setting the account up, and can change it in Settings; accounts set up before owners were asked follow their **Primary Identity** (Discord or Twitch). A chosen one can't match another account's.
- **Account Email**: User-owned email for account mail; suggested from a provider on first sign-in and never overwritten by providers.
- **Twitch Clip Import**: Server-side copy of a clip from the user's own Twitch channel into their **Library**, filed like an upload. _Avoid_: calling an import an "upload" in UI copy; nothing leaves the user's machine.
- **Clip Source**: External origin of an imported **Clip** (provider + provider clip id); unique per owner.
- **Tier**: What an **Account** may keep and add (`Free`, `Plus`, `Pro`, `Unlimited`): the better of any **Granted Tier** and the best active/trialing/past-due Stripe subscription, else `Free`. Computed on demand, never stored. _Avoid_: calling Unlimited "Admin", which is a **Role**.
- **Granted Tier**: `Plus`, `Pro`, or `Unlimited` assigned by an admin rather than paid for. _Avoid_: "Whitelist", which is gone.
- **Role**: Permissions (`Viewer`, `Editor` default, `Admin`), independent of **Tier**.
- **Flag Preview**: Feature flags an **Admin** fixed on or off for one browser, signed in or out, without rolling them out. Kept in a cookie for 7 days; signing out leaves it.
- **Grace**: The 14-day period an **Account** over its **Tier**'s minute limit keeps over-limit clips before they are exported and deleted. Picked clips are kept first, then newest, stopping at the first clip that would exceed the limit; binned clips go first.
- **Export**: A zip download of an **Account**'s clips, kept for 28 days (user-requested or created when a **Grace** ends).
- **Used Seconds**: Total billable seconds across an **Account**'s live clips (each clip counts for at least 10 seconds, including reserved uploads and binned clips, excluding `upload_failed`). Plans are displayed to users in minutes.
- **Watch Room**: A Discord Activity voice-channel instance where participants watch clips in sync. _Avoid_: "party" or "session" in Watch Room code (**Gaming Session** already means something else).
- **Room Guest / Room Member / Room Host / Room Queue**: Guests have no linked Reelshelf account (watch and react only); Members can queue their own clips (shown only while they are in the room); Host controls playback and queue (first connected member, then longest-connected).
