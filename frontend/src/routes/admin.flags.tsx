import { createFileRoute } from "@tanstack/react-router";
import { AdminFlagsPage } from "@/components/Reelshelf/AdminFlagsPage";

export const Route = createFileRoute("/admin/flags")({
  component: AdminFlagsPage,
});
