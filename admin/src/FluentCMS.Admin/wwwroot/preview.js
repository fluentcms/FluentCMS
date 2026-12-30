// The admin's side of the preview frame's postMessage contract (spec 4.12). The checks of a message are the app's; this
// hands on only what the window of the pane's frame posted, as JSON, and each load of the frame, and posts the app's
// messages to the origin it names alone. It also posts the preview token into the frame (ADR 0016), and hands on that the
// page's Content-Security-Policy blocked that. The frame is found in the pane each time, since a reload puts a new one in its place.

function frameOf(pane) {
    return pane.querySelector("iframe")?.contentWindow ?? null;
}

export function listen(pane, target) {
    const receive = event => {
        if (event.source === null || event.source !== frameOf(pane)) {
            return;
        }

        let message;
        try {
            message = JSON.stringify(event.data);
        } catch {
            return;
        }

        if (typeof message === "string") {
            // The app may be gone, or the message refused there; neither is the page's to see.
            target.invokeMethodAsync("ReceiveAsync", event.origin, message).catch(() => { });
        }
    };
    // A load does not bubble, so the pane takes it as it is captured, from whichever frame is in the pane. The empty document
    // of a frame that a form is posted into loads too, and is the only one this page can read.
    const loaded = event => {
        if (event.target instanceof HTMLIFrameElement && event.target.contentDocument === null) {
            target.invokeMethodAsync("LoadedAsync").catch(() => { });
        }
    };
    // A policy that only reports lets the form go.
    const blocked = event => {
        if (event.effectiveDirective === "form-action" && event.disposition === "enforce") {
            target.invokeMethodAsync("BlockedAsync").catch(() => { });
        }
    };
    document.addEventListener("securitypolicyviolation", blocked);
    window.addEventListener("message", receive);
    pane.addEventListener("load", loaded, true);
    return {
        dispose: () => {
            document.removeEventListener("securitypolicyviolation", blocked);
            window.removeEventListener("message", receive);
            pane.removeEventListener("load", loaded, true);
        },
    };
}

export function post(pane, origin, message) {
    frameOf(pane)?.postMessage(JSON.parse(message), origin);
}

// Posts the field to the address in the pane's frame, and says whether it could. A form whose target no frame has opens a
// new tab, with the token, so the frame gets a name of its own and has to be found by it. The name is set on the window of
// its empty document: Chromium and WebKit do not take one set on the element once the frame is in the page.
export function submit(pane, url, field, value) {
    const frame = frameOf(pane);
    if (frame === null) {
        return false;
    }

    const name = `fluentcms-preview-${crypto.getRandomValues(new Uint32Array(4)).join("-")}`;
    frame.name = name;
    if (window[name] !== frame) {
        return false;
    }

    const form = document.createElement("form");
    form.hidden = true;
    form.method = "post";
    form.action = url;
    form.target = name;
    const input = document.createElement("input");
    input.type = "hidden";
    input.name = field;
    input.value = value;
    form.append(input);
    document.body.append(form);
    try {
        // Not form.submit() or form.remove(), which a field of that name would hide.
        HTMLFormElement.prototype.submit.call(form);
    } catch {
        // Firefox throws where the page's policy blocks the form, which the violation it raises says too.
    } finally {
        Element.prototype.remove.call(form);
    }

    return true;
}
