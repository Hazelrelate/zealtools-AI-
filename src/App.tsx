import React, { Suspense, lazy } from "react";
import { ToolbarView } from "./views/ToolbarView";

const ResultView = lazy(() =>
  import("./views/ResultView").then((m) => ({ default: m.ResultView }))
);
const SettingsView = lazy(() =>
  import("./views/SettingsView").then((m) => ({ default: m.SettingsView }))
);

export const App: React.FC = () => {
  const params = new URLSearchParams(window.location.search);
  const view = params.get("view") ?? "settings";

  if (view === "toolbar") {
    return <ToolbarView />;
  }

  return (
    <Suspense fallback={<div className="h-full w-full bg-transparent" />}>
      {view === "result" ? <ResultView /> : <SettingsView />}
    </Suspense>
  );
};

export default App;
