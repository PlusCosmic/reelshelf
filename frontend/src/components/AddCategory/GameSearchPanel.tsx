import type { Ref } from "react";
import { IconPhoto, IconPlus, IconSearch } from "@tabler/icons-react";
import type { GameSearchResult } from "@/api-client";
import { addGameCopy } from "@/copy/addGame";

export function GameSearchPanel({
  debouncedSearch,
  inputRef,
  isSaving,
  isSearching,
  onAddGame,
  search,
  searchResults,
  setSearch,
}: {
  debouncedSearch: string;
  /** The title field, which the dialog puts focus in when it opens on this tab. */
  inputRef?: Ref<HTMLInputElement>;
  isSaving: boolean;
  isSearching: boolean;
  onAddGame: (igdbId: number) => void;
  search: string;
  searchResults: GameSearchResult[];
  setSearch: (search: string) => void;
}) {
  return (
    <div className="rs-modal-panel" role="tabpanel">
      <label className="rs-field">
        <span>{addGameCopy.search.label}</span>
        <span className="rs-input-shell">
          <IconSearch size={16} />
          <input
            ref={inputRef}
            value={search}
            onChange={(event) => setSearch(event.currentTarget.value)}
            placeholder={addGameCopy.search.placeholder}
          />
          {isSearching ? (
            <span
              className="rs-spinner"
              aria-label={addGameCopy.search.searching}
            />
          ) : null}
        </span>
      </label>

      {debouncedSearch.length >= 2 ? (
        <div className="rs-game-results">
          {searchResults.map((game) => (
            <button
              className="rs-game-result"
              key={game.igdbId}
              type="button"
              onClick={() => onAddGame(game.igdbId)}
              disabled={isSaving}
            >
              {game.coverUrl ? (
                <img src={game.coverUrl} alt="" loading="lazy" />
              ) : (
                <span className="rs-game-result-fallback">
                  <IconPhoto size={20} />
                </span>
              )}
              <span>{game.name}</span>
              <IconPlus size={16} />
            </button>
          ))}
          {!isSearching && searchResults.length === 0 ? (
            <p className="rs-modal-note">{addGameCopy.search.noResults}</p>
          ) : null}
        </div>
      ) : (
        <p className="rs-modal-note">{addGameCopy.search.hint}</p>
      )}
    </div>
  );
}
