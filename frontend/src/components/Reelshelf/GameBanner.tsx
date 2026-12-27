import type { CSSProperties } from "react";
import { IconPlus, IconTrash } from "@tabler/icons-react";
import { libraryCopy } from "@/copy/library";
import { StitchedDot } from "./StitchedDot";
import { StatLine, type ClipTotals } from "./primitives/Stats";
import { bookBinding, type GameShelfItem } from "./reelshelf-model";

type GameBannerProps = {
  game: GameShelfItem;
  totals: ClipTotals;
  /** Left out, with `onPutBack`, where the banner is only an example. */
  onUpload?: () => void;
  onPutBack?: () => void;
  /** Offered only for an empty book: takes it off the shelf. */
  onRemove?: () => void;
  /** The game's name is the page's heading, unless the page already has one. */
  heading?: "h1" | "h2";
};

/**
 * The header for a pulled-out game: its key art behind a scrim with the cover beside the title, or,
 * for a game without key art, its cloth laid flat.
 */
export function GameBanner({
  game,
  totals,
  onUpload,
  onPutBack,
  onRemove,
  heading: Heading = "h1",
}: GameBannerProps) {
  const binding = bookBinding(game);
  const withArt = Boolean(game.keyArtUrl);

  return (
    <section
      className={`rs-game-banner${withArt ? " with-art" : " cloth"}${binding.light && !withArt ? " light" : ""}`}
      style={
        { "--cloth": binding.cloth, "--ink": binding.ink } as CSSProperties
      }
      aria-labelledby="rs-game-banner-title"
    >
      {withArt ? (
        <img className="rs-game-banner-art" src={game.keyArtUrl!} alt="" />
      ) : game.coverUrl && game.clipCount > 0 ? (
        <img className="rs-game-banner-weave" src={game.coverUrl} alt="" />
      ) : null}
      {game.coverUrl ? (
        <img
          className={`rs-game-banner-cover${game.clipCount === 0 ? " empty" : ""}`}
          src={game.coverUrl}
          alt=""
        />
      ) : null}
      <div className="rs-game-banner-text">
        <div className="rs-eyebrow">
          {libraryCopy.banner.eyebrow(game.isCustom)}
        </div>
        <Heading id="rs-game-banner-title" className="rs-display">
          {game.name}
        </Heading>
        <p className="rs-game-banner-stats">
          {game.clipCount === 0 ? (
            libraryCopy.banner.empty
          ) : (
            <>
              <StatLine totals={totals} />
              {game.unviewedCount > 0 ? (
                <span className="rs-game-banner-new">
                  <StitchedDot />
                  {libraryCopy.newCount(game.unviewedCount)}
                </span>
              ) : null}
            </>
          )}
        </p>
      </div>
      {onUpload || onPutBack ? (
        <div className="rs-game-banner-actions">
          {onUpload ? (
            <button type="button" className="rs-primary" onClick={onUpload}>
              <IconPlus size={16} aria-hidden="true" />
              {libraryCopy.banner.addClips}
            </button>
          ) : null}
          {onPutBack ? (
            <button
              type="button"
              className="rs-game-banner-back"
              onClick={onPutBack}
            >
              {libraryCopy.banner.putBack}
            </button>
          ) : null}
          {onRemove && game.clipCount === 0 ? (
            <button
              type="button"
              className="rs-game-banner-back rs-game-banner-remove"
              onClick={onRemove}
            >
              <IconTrash size={16} aria-hidden="true" />
              {libraryCopy.banner.removeBook}
            </button>
          ) : null}
        </div>
      ) : null}
    </section>
  );
}
