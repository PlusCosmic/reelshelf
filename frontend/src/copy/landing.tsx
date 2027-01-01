import { commonCopy } from "./common";
import { formatCount, planLimits } from "./planLimits";

const providers = (includeApple: boolean) =>
  includeApple
    ? "Discord, Twitch, Google or Apple"
    : "Discord, Twitch or Google";

/** The signed-out front page, in the order it reads. */
export const landingCopy = {
  signIn: "Sign in",
  hero: {
    eyebrow: "A personal clip library",
    title: (
      <>
        Every clip, <em>on one shelf</em>.
      </>
    ),
    copy: "Your gameplay clips, sorted by game and by night. Share one with a link, or watch them back with friends on Discord.",
    cta: "Start your shelf",
    fineprint: (includeApple: boolean) =>
      `Free for up to ${formatCount(planLimits.free.minutes)} min of clips. Sign in with ${providers(includeApple)}.`,
  },
  /** The refreshed page (the "landing-refresh" flag), in the order it reads. */
  refreshed: {
    title: (
      <>
        Every clip, <em>on one shelf.</em>
      </>
    ),
    copy: "Your gameplay clips, sorted by game and by night.",
    free: `Keep up to ${formatCount(planLimits.free.minutes)} minutes of clips for free.`,
    noCard: "No card needed.",
    pauseShelf: "Pause shelf",
    resumeShelf: "Resume shelf",
    how: {
      title: "For the clips you go back to",
      folder: {
        title: "Bring your clips",
        copy: "Add a folder or import from Twitch. Download your clips any time.",
      },
      link: {
        title: "Send a favourite",
        copy: "Share one clip with a link. Friends can watch without signing in.",
      },
      discord: {
        title: "Watch on Discord",
        copy: (
          <>
            Queue clips from your shelf and watch together with the{" "}
            <span>Reelshelf Discord Activity</span>.
          </>
        ),
      },
    },
    signInWith: (includeApple: boolean) =>
      `Sign in with ${providers(includeApple)}.`,
    copyright: (year: number) => `© ${year} Reelshelf`,
  },
  /** Tags on the example clips floating over the hero, by the example game's slug. */
  previewTags: {
    "arc-raiders": "clutch",
    "marvel-rivals": "fail",
    balatro: "highlight",
    "apex-legends": "story",
  },
  shelfDemo: {
    label: "An example shelf",
    eyebrow: "Your library",
    stat: (clips: number, games: number) =>
      `${commonCopy.clips(clips)} across ${games} games. Pull one out.`,
    /** Under the shelf: the book that's out, and why these games are on it. */
    popularToday: "Popular today",
    stop: "Stop the shelf moving",
    start: "Let the shelf move again",
  },
  features: {
    eyebrow: "What's on the shelf",
    title: (
      <>
        Built for the clips you <em>actually</em> go back to.
      </>
    ),
    items: {
      books: {
        title: "A book for every game",
        copy: "Each with its real cover on the spine.",
      },
      bulkUpload: {
        title: "Drop in a whole night",
        copy: "Drag a folder onto a book. Twitch clips copy straight across.",
      },
      sessions: {
        title: "Sessions by night",
        copy: "One game, one evening, kept together.",
      },
      download: {
        title: "Nothing gets stuck here",
        copy: "Download any clip back to your computer whenever you like.",
      },
      watchRoom: {
        title: "Watch together on Discord",
        copy: "Queue clips from your shelves and watch them in the voice channel.",
      },
      sharing: {
        title: "One clip, one link",
        copy: "It plays for anyone you send it to. No account needed.",
      },
    },
  },
  steps: {
    eyebrow: "How it works",
    title: (
      <>
        Three steps, <em>no setup</em>.
      </>
    ),
    items: (includeApple: boolean) => [
      {
        title: "Sign in",
        copy: `With ${providers(includeApple)}. No card needed.`,
      },
      {
        title: "Drop your clips",
        copy: "Drag a folder onto a game's book, or bring them over from Twitch.",
      },
      {
        title: "Watch them back",
        copy: "Each night is already grouped. Press play.",
      },
    ],
  },
  closing: {
    title: (
      <>
        Your shelf is <em>waiting</em>.
      </>
    ),
    copy: "Sign in and drop in your first night.",
  },
  footer: {
    tagline: "for the clips worth keeping",
    copyright: (year: number) => `© ${year} Reelshelf. All rights reserved.`,
    terms: "Terms",
    privacy: "Privacy",
  },
} as const;
