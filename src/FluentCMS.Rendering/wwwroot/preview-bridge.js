// The page's side of the admin's `fluentcms-preview` protocol, version 2. A custom element rather than a page script, so
// that it keeps working across enhanced navigation: it says `ready` when a draft page is shown, answers the admin's
// `hello` with `ready`, reloads on `refresh`, and says `navigated` when an enhanced navigation removes it. It speaks to
// the admin's origin only, and no message carries the token.
const protocol = "fluentcms-preview";
const version = 2;

class PreviewBridge extends HTMLElement {
  #admin = null;
  #origin = null;
  #receive = null;

  connectedCallback() {
    const { adminOrigin, type, id, locale } = this.dataset;
    if (window.parent === window || !adminOrigin || !type || !id || !locale) {
      return;
    }

    this.#admin = window.parent;
    this.#origin = adminOrigin;
    const entry = { type, id, locale };
    const ready = () => this.#post({ type: "ready", url: window.location.href, entry });

    this.#receive = (event) => {
      const data = event.data;
      if (event.origin !== this.#origin || event.source !== this.#admin || typeof data !== "object" || data === null) {
        return;
      }
      if (data.protocol !== protocol || !Number.isInteger(data.version) || data.version < 1 || data.version > version) {
        return;
      }
      if (data.type === "hello") {
        ready();
      } else if (data.type === "refresh") {
        window.location.reload();
      }
    };

    window.addEventListener("message", this.#receive);
    ready();
  }

  disconnectedCallback() {
    if (!this.#receive) {
      return;
    }
    window.removeEventListener("message", this.#receive);
    this.#receive = null;
    this.#post({ type: "navigated", url: window.location.href });
  }

  #post(message) {
    this.#admin.postMessage({ protocol, version, ...message }, this.#origin);
  }
}

if (!customElements.get("fluentcms-preview")) {
  customElements.define("fluentcms-preview", PreviewBridge);
}
