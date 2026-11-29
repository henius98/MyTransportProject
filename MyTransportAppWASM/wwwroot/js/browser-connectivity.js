let onlineHandler = null;

export function onOnline(dotNetHelper) {
  disposeOnlineListener();
  if (
    typeof window === "undefined" ||
    typeof window.addEventListener !== "function"
  ) {
    return;
  }

  onlineHandler = () => {
    dotNetHelper?.invokeMethodAsync?.("OnBrowserOnline")?.catch?.(() => {});
  };
  window.addEventListener("online", onlineHandler);
}

export function disposeOnlineListener() {
  if (
    onlineHandler &&
    typeof window !== "undefined" &&
    typeof window.removeEventListener === "function"
  ) {
    window.removeEventListener("online", onlineHandler);
  }
  onlineHandler = null;
}
