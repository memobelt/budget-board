import { StrictMode, Suspense } from "react";
import { createRoot } from "react-dom/client";
import "@teelur/budget-board-ui/styles.css";
import "@fontsource-variable/ibm-plex-sans/index.css";
import "@fontsource-variable/plus-jakarta-sans/index.css";
import "./index.css";
import "react-grid-layout/css/styles.css";
import "react-resizable/css/styles.css";
import App from "~/App";
import "~/shared/dayjs.ts";
import "~/i18n/config.ts";
import LoadingScreen from "./components/LoadingScreen/LoadingScreen";

// Updating the app deletes the previous version's files, so a tab that was already open can't load
// pages it hasn't shown yet. Reloading switches it to the new version. If it only just reloaded,
// something else is wrong, so leave it rather than reload forever.
window.addEventListener("vite:preloadError", () => {
  const storageKey = "lastMissingFileReload";
  const lastReload = Number(sessionStorage.getItem(storageKey) ?? 0);

  if (Date.now() - lastReload > 10_000) {
    sessionStorage.setItem(storageKey, Date.now().toString());
    window.location.reload();
  }
});

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Suspense fallback={<LoadingScreen />}>
      <App />
    </Suspense>
  </StrictMode>,
);
