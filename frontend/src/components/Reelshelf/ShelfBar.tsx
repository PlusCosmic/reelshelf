import type { CSSProperties } from "react";
import { useEffect, useRef, useState } from "react";
import { flushSync } from "react-dom";
import {
  IconArrowUp,
  IconCheck,
  IconChevronDown,
  IconSearch,
  IconX,
} from "@tabler/icons-react";
import { libraryCopy } from "@/copy/library";
import { bookBinding, type GameShelfItem } from "./reelshelf-model";
import { StitchedDot } from "./StitchedDot";

type ShelfBarProps = {
  shelf: GameShelfItem[];
  selected: GameShelfItem | null;
  unviewedTotal: number;
  clipTotal: number;
  query: string;
  onQueryChange: (value: string) => void;
  onChoose: (game: GameShelfItem | null) => void;
  onBackToShelf: () => void;
};

/**
 * Whether the bar has taken over from the shelf. It takes over once the whole shelf and its header have scrolled
 * up under the topbar, and hands back once they show again beneath the bar. In between, the last of the shelf is
 * behind the bar and nothing changes hands. That is where a list shown from its start comes to rest, and where a
 * search that finds little leaves the page, so the bar (and the search box being typed in) stays as the list changes.
 *
 * `shelfEdge` sits where the shelf ends and holds two markers, placed by the stylesheet from the topbar's and the
 * bar's heights: the first leaves the window as the shelf goes under the topbar, the second is in it while any of
 * the shelf shows below the bar. Their heights can change (a phone turned on its side) without this looking again.
 */
function useTakenOver(shelfEdge: HTMLElement | null) {
  const [takenOver, setTakenOver] = useState(false);
  useEffect(() => {
    if (!shelfEdge || typeof IntersectionObserver === "undefined") return;
    const [underTopbar, underBar] = shelfEdge.children;
    const observer = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (entry.target === underTopbar && !entry.isIntersecting)
          setTakenOver(true);
        if (entry.target === underBar && entry.isIntersecting)
          setTakenOver(false);
      }
    });
    observer.observe(underTopbar);
    observer.observe(underBar);
    return () => observer.disconnect();
  }, [shelfEdge]);
  return takenOver;
}

/** Three books on a plank: the "All games" mark, standing in for a single game's cover. */
function AllGamesMark() {
  return (
    <svg className="rs-shelfbar-mark" viewBox="0 0 26 35" aria-hidden="true">
      <rect x="1" y="5" width="7" height="27" rx="1" fill="var(--fill)" />
      <rect x="9.5" y="2" width="6" height="30" rx="1" fill="var(--accent)" />
      <rect
        x="17"
        y="8"
        width="6"
        height="24"
        rx="1"
        fill="var(--fill)"
        transform="rotate(8 20 32)"
      />
      <rect x="0" y="32" width="26" height="2.5" rx="1" fill="var(--fg)" />
    </svg>
  );
}

function GameMark({ game }: { game: GameShelfItem }) {
  const { cloth } = bookBinding(game);
  return (
    <span
      className={`rs-shelfbar-cover${game.clipCount === 0 ? " empty" : ""}`}
      style={{ "--cloth": cloth } as CSSProperties}
      aria-hidden="true"
    >
      {game.coverUrl ? <img src={game.coverUrl} alt="" /> : null}
    </span>
  );
}

/**
 * The bar that takes over from the bookcase once it has scrolled away: which game the list shows,
 * a switcher to choose another, search, and a way back up to the shelf. It goes straight after the
 * shelf, and is shown once that has scrolled out of view; until then the shelf itself is the control.
 */
export function ShelfBar(props: ShelfBarProps) {
  const [shelfEdge, setShelfEdge] = useState<HTMLElement | null>(null);
  const visible = useTakenOver(shelfEdge);
  return (
    <>
      <div className="rs-shelfbar-reach" ref={setShelfEdge} aria-hidden="true">
        <span className="rs-shelfbar-reach-topbar" />
        <span className="rs-shelfbar-reach-bar" />
      </div>
      <Bar {...props} visible={visible} />
    </>
  );
}

function Bar({
  visible,
  shelf,
  selected,
  unviewedTotal,
  clipTotal,
  query,
  onQueryChange,
  onChoose,
  onBackToShelf,
}: ShelfBarProps & { visible: boolean }) {
  const [open, setOpen] = useState(false);
  const [searching, setSearching] = useState(false);
  const switcherRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);
  const searchToggleRef = useRef<HTMLButtonElement>(null);
  // On a phone the search takes the game's place in the bar. A search still applied keeps it there, so a
  // narrowed list always says what it is narrowed to.
  const searchOpen = searching || query !== "";

  useEffect(() => {
    if (!open) return;
    const onPointerDown = (event: PointerEvent) => {
      if (!switcherRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setOpen(false);
        triggerRef.current?.focus();
      }
    };
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [open]);

  // Scrolling back up to the shelf hands control back to it.
  const isOpen = open && visible;

  const newCount = selected ? selected.unviewedCount : unviewedTotal;
  const name = selected?.name ?? libraryCopy.shelfBar.allGames;
  // The list of games leaves the page as it closes, and would take focus with it to nowhere. Closed from inside,
  // it hands focus back to the button that opened it, which then names the game the list shows.
  const closeGames = () => {
    triggerRef.current?.focus();
    setOpen(false);
  };
  const choose = (game: GameShelfItem | null) => {
    closeGames();
    onChoose(game);
  };

  const toggleSearch = () => {
    if (searchOpen) {
      // Closing the search ends it: the list goes back to every clip rather than staying narrowed out of sight.
      setSearching(false);
      if (query !== "") onQueryChange("");
      searchToggleRef.current?.focus();
      return;
    }
    // The box is laid out before it takes focus, inside the tap that asked for it, so a phone raises its keyboard.
    flushSync(() => setSearching(true));
    searchInputRef.current?.focus();
  };

  return (
    <div className={`rs-shelfbar-anchor${visible ? " visible" : ""}`}>
      <div
        className="rs-shelfbar"
        role="region"
        aria-label={libraryCopy.shelfBar.label}
        aria-hidden={!visible}
        inert={!visible}
        style={
          selected
            ? ({ "--cloth": bookBinding(selected).cloth } as CSSProperties)
            : undefined
        }
      >
        <div
          className={`rs-shelfbar-switcher${searchOpen ? " searching" : ""}`}
          ref={switcherRef}
        >
          <button
            type="button"
            ref={triggerRef}
            className="rs-shelfbar-trigger"
            aria-expanded={isOpen}
            aria-controls="rs-shelfbar-games"
            aria-label={libraryCopy.shelfBar.trigger(name, newCount)}
            onClick={() => setOpen((value) => !value)}
          >
            {selected ? <GameMark game={selected} /> : <AllGamesMark />}
            <span className="rs-shelfbar-name rs-display">{name}</span>
            {newCount > 0 ? (
              <span className="rs-shelfbar-new">
                <StitchedDot />
                <span>{libraryCopy.newCount(newCount)}</span>
              </span>
            ) : null}
            <IconChevronDown
              className="rs-shelfbar-chevron"
              size={16}
              aria-hidden="true"
            />
          </button>

          {isOpen ? (
            <>
              <div
                className="rs-shelfbar-backdrop"
                aria-hidden="true"
                onClick={closeGames}
              />
              <div
                id="rs-shelfbar-games"
                className="rs-shelfbar-menu"
                role="group"
                aria-label={libraryCopy.shelfBar.chooseGame}
              >
                <div className="rs-shelfbar-menu-head">
                  <span className="rs-display">
                    {libraryCopy.shelfBar.chooseGame}
                  </span>
                  <button
                    type="button"
                    className="rs-icon-button"
                    aria-label={libraryCopy.shelfBar.closeGames}
                    onClick={closeGames}
                  >
                    <IconX size={18} aria-hidden="true" />
                  </button>
                </div>
                <button
                  type="button"
                  className={`rs-shelfbar-option${selected ? "" : " current"}`}
                  aria-pressed={!selected}
                  onClick={() => choose(null)}
                >
                  <AllGamesMark />
                  <span className="rs-shelfbar-option-name">
                    {libraryCopy.shelfBar.allGames}
                  </span>
                  <span className="rs-shelfbar-option-count">
                    {libraryCopy.shelfBar.optionClips(clipTotal)}
                  </span>
                  <span className="rs-shelfbar-option-new">
                    {unviewedTotal > 0 ? (
                      <>
                        <StitchedDot />
                        {libraryCopy.newCount(unviewedTotal)}
                      </>
                    ) : null}
                  </span>
                  <span className="rs-shelfbar-option-check">
                    {selected ? null : (
                      <IconCheck size={18} aria-hidden="true" />
                    )}
                  </span>
                </button>
                {shelf.map((game) => {
                  const current = game.id === selected?.id;
                  return (
                    <button
                      key={game.id}
                      type="button"
                      className={`rs-shelfbar-option${current ? " current" : ""}${game.clipCount === 0 ? " empty" : ""}`}
                      aria-pressed={current}
                      onClick={() => choose(game)}
                    >
                      <GameMark game={game} />
                      <span className="rs-shelfbar-option-name">
                        {game.name}
                      </span>
                      <span className="rs-shelfbar-option-count">
                        {libraryCopy.shelfBar.optionClips(game.clipCount)}
                      </span>
                      <span className="rs-shelfbar-option-new">
                        {game.unviewedCount > 0 ? (
                          <>
                            <StitchedDot />
                            {libraryCopy.newCount(game.unviewedCount)}
                          </>
                        ) : null}
                      </span>
                      <span className="rs-shelfbar-option-check">
                        {current ? (
                          <IconCheck size={18} aria-hidden="true" />
                        ) : null}
                      </span>
                    </button>
                  );
                })}
              </div>
            </>
          ) : null}
        </div>

        <label
          className={`rs-shelfbar-search${searchOpen ? " open" : ""}`}
          aria-label={libraryCopy.shelfBar.searchLabel}
        >
          <IconSearch size={16} aria-hidden="true" />
          <input
            ref={searchInputRef}
            type="search"
            value={query}
            // Once in use the box stays open while it is emptied, whichever search box the query came from.
            onFocus={() => setSearching(true)}
            placeholder={libraryCopy.shelfBar.searchPlaceholder(selected?.name)}
            onChange={(event) => onQueryChange(event.target.value)}
          />
        </label>
        <button
          type="button"
          ref={searchToggleRef}
          className="rs-shelfbar-search-toggle rs-icon-button"
          aria-label={
            searchOpen
              ? libraryCopy.shelfBar.closeSearch
              : libraryCopy.shelfBar.searchLabel
          }
          aria-expanded={searchOpen}
          onClick={toggleSearch}
        >
          {searchOpen ? (
            <IconX size={18} aria-hidden="true" />
          ) : (
            <IconSearch size={18} aria-hidden="true" />
          )}
        </button>

        {/* On a phone only the arrow shows, so the button carries its name itself. */}
        <button
          type="button"
          className="rs-shelfbar-back"
          aria-label={libraryCopy.shelfBar.backToShelf}
          onClick={onBackToShelf}
        >
          <IconArrowUp size={16} aria-hidden="true" />
          <span>{libraryCopy.shelfBar.backToShelf}</span>
        </button>
      </div>
    </div>
  );
}
