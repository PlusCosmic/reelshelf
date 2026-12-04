# Frontend Copy

Every word the site shows people lives in `frontend/src/copy/` (enforced by `reelshelf/no-jsx-copy` and `copy.test.ts`).

## Voice

Reelshelf is the friend who keeps the good tapes: quiet confidence, never shouting.

1. **Quiet confidence over hype.** No "ultimate", "epic", "insane" or "magically", and no exclamation marks. Describe the thing clearly and trust it to be good.
2. **Plain words, said once.** Short, active sentences. Say what happened and what to do next. Never pass engineering jargon (`ETag`, `protocol`, `modal`, `IGDB`, `encode`, `endpoint`, `quota`) to users.
3. **Use the shelf metaphor lightly.** "Add a game", not "Add a new book to your bookshelf category".
4. **Warm when it matters, straight when it counts.** Empty states, finished uploads, and greetings can have warmth. Errors, billing, deletion, and moderation are calm, exact, and never joke.

## Words we use

| Word        | Means                                                                      |
| ----------- | -------------------------------------------------------------------------- |
| library     | Everything someone keeps on Reelshelf. Not "archive".                      |
| shelf       | The bookcase of games at the top of the library ("on the shelf").          |
| book        | One game's clips on the shelf, or a custom category.                       |
| clip        | One video. Not "video" unless referring to the file itself.                |
| session     | Clips from one game on one night, grouped automatically.                   |
| collection  | Clips someone grouped together (API calls this a `Playlist`).              |
| share link  | Public link that lets anyone watch one clip.                               |
| plan        | Free, Plus, Pro, or Unlimited.                                             |
| sign in/out | Verbs (never "log in/out"); "sign-in" is the noun (e.g. "linked sign-in"). |

## House style

- **British English**: organised, colour, uncategorised, theatre.
- **Natural contractions**: "couldn't", "you'll", "isn't", "didn't".
- **Destructive actions**: always state **"permanently"** and **"can't be undone"** — clarity beats voice.
- **Errors**: say what didn't happen, then what to do ("Your library didn't load. Try again."). Say "nothing changed" or "nothing was charged" when true.
- **Sentence case** for headings, buttons, and labels. Buttons are verbs ("Add clips", "Share", "Make collection").
- **We and you**: "we" is Reelshelf, "you" is the reader, clips are "your clips".
- **Punctuation**: straight apostrophes and quotes (`'` and `"`) in source; `·` separates facts on one line; `…` ends ongoing actions ("Uploading…") and buttons that open a further step ("Delete account…").
- **Numbers**: format counts through `formatCount`, `toLocaleString`, `plural`, or `commonCopy.clips`.
- **Writing entries**: keep entries in page order, pass links/components in from the caller rather than routing inside copy, and keep legal documents (`terms.tsx`, `privacy.tsx`) whole. Update their "last updated" date whenever promises change.
