// Tells the review queue when the window comes back into view, since nothing polls.
export function listen(target) {
    const listener = () => {
        if (document.visibilityState === "visible") {
            target.invokeMethodAsync("ReturnedAsync");
        }
    };
    document.addEventListener("visibilitychange", listener);
    return { dispose: () => document.removeEventListener("visibilitychange", listener) };
}
