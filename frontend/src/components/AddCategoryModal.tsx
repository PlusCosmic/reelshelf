import { useEffect, useRef, useState } from "react";
import type { FormEvent, ReactNode, RefObject } from "react";
import type { GameCategoryResponse } from "@/api-client";
import { Dialog } from "@pluscosmic/ui";
import { CustomCategoryPanel } from "@/components/AddCategory/CustomCategoryPanel";
import { GameSearchPanel } from "@/components/AddCategory/GameSearchPanel";
import {
  type AddCategoryTab,
  ModalTabs,
} from "@/components/AddCategory/ModalTabs";
import {
  useAddCustomCategory,
  useAddGameFromIgdb,
  useGameSearch,
} from "@/hooks/queries";
import { useDebouncedValue } from "@/shared/hooks/useDebouncedValue";
import { addGameCopy } from "@/copy/addGame";

interface AddCategoryModalProps {
  opened: boolean;
  onClose: () => void;
  /** Clips dropped on New book, waiting for the game they belong to. */
  pendingClipCount?: number;
  onAdded?: (category: GameCategoryResponse) => void;
}

/**
 * Opens the dialog inside it ready to type: focus goes to the first field rather than staying on the dialog. As the
 * dialog's parent its effect runs after the dialog's own, which notes what had focus so it can give it back on
 * closing, and so that still sees the button that opened it.
 */
function FocusFieldOnOpen({
  field,
  children,
}: {
  field: RefObject<HTMLInputElement | null>;
  children: ReactNode;
}) {
  useEffect(() => {
    field.current?.focus({ preventScroll: true });
  }, [field]);
  return children;
}

export function AddCategoryModal({
  opened,
  onClose,
  pendingClipCount = 0,
  onAdded,
}: AddCategoryModalProps) {
  const [activeTab, setActiveTab] = useState<AddCategoryTab>("search");
  const [search, setSearch] = useState("");
  const [customName, setCustomName] = useState("");
  const [customCoverUrl, setCustomCoverUrl] = useState("");
  const debouncedSearch = useDebouncedValue(search.trim());
  // The first field of whichever tab is showing: the game's title, or a category's name.
  const firstFieldRef = useRef<HTMLInputElement>(null);

  const { data: searchResults = [], isLoading: isSearching } =
    useGameSearch(debouncedSearch);
  const addFromIgdbMutation = useAddGameFromIgdb();
  const addCustomMutation = useAddCustomCategory();
  const isSaving = addFromIgdbMutation.isPending || addCustomMutation.isPending;
  const error = addFromIgdbMutation.error ?? addCustomMutation.error;

  if (!opened) return null;

  const handleAddFromIgdb = (igdbId: number) => {
    addFromIgdbMutation.mutate(igdbId, {
      onSuccess: (category) => {
        setSearch("");
        onAdded?.(category);
        onClose();
      },
    });
  };

  const handleAddCustom = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const name = customName.trim();
    if (!name) return;

    addCustomMutation.mutate(
      { name, coverUrl: customCoverUrl.trim() || undefined },
      {
        onSuccess: (category) => {
          setCustomName("");
          setCustomCoverUrl("");
          onAdded?.(category);
          onClose();
        },
      },
    );
  };

  return (
    <FocusFieldOnOpen field={firstFieldRef}>
      <Dialog
        eyebrow={addGameCopy.eyebrow}
        title={
          pendingClipCount > 0
            ? addGameCopy.pendingTitle(pendingClipCount)
            : addGameCopy.title
        }
        busy={isSaving}
        onClose={onClose}
      >
        <ModalTabs activeTab={activeTab} setActiveTab={setActiveTab} />

        {activeTab === "search" ? (
          <GameSearchPanel
            debouncedSearch={debouncedSearch}
            inputRef={firstFieldRef}
            isSaving={isSaving}
            isSearching={isSearching}
            onAddGame={handleAddFromIgdb}
            search={search}
            searchResults={searchResults}
            setSearch={setSearch}
          />
        ) : (
          <CustomCategoryPanel
            customCoverUrl={customCoverUrl}
            customName={customName}
            inputRef={firstFieldRef}
            isSaving={isSaving}
            isSubmitting={addCustomMutation.isPending}
            onSubmit={handleAddCustom}
            setCustomCoverUrl={setCustomCoverUrl}
            setCustomName={setCustomName}
          />
        )}

        {error ? (
          <p className="rs-modal-error">
            {error instanceof Error ? error.message : addGameCopy.addFailed}
          </p>
        ) : null}
      </Dialog>
    </FocusFieldOnOpen>
  );
}
