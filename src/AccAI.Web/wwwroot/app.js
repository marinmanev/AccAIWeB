window.accai = {
  // Saves a file sent from the server. Works in desktop browsers, Android Chrome and iOS Safari (13+), which all honour
  // the download attribute on a blob link; iOS shows its own "Download" sheet and keeps the file in the Files app.
  download: async (fileName, contentType, streamRef) => {
    const buffer = await streamRef.arrayBuffer();
    const url = URL.createObjectURL(new Blob([buffer], { type: contentType }));
    const a = document.createElement("a");
    a.href = url;
    a.download = fileName;
    a.rel = "noopener";
    document.body.appendChild(a);
    a.click();
    a.remove();
    // iOS needs the URL a little longer while it shows the download sheet.
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  },
  scrollToEnd: (el) => { if (el) el.scrollTop = el.scrollHeight; },
};

(() => {
  const root = document.documentElement;

  // The visible height, which on phones shrinks while the on-screen keyboard is open. Full-screen dialogs use it so their
  // buttons stay above the keyboard (iOS Safari does not resize the page for the keyboard).
  const setViewportHeight = () => {
    const h = window.visualViewport ? window.visualViewport.height : window.innerHeight;
    root.style.setProperty("--app-vh", `${Math.round(h)}px`);
  };
  setViewportHeight();
  (window.visualViewport || window).addEventListener("resize", setViewportHeight);
  window.addEventListener("orientationchange", () => setTimeout(setViewportHeight, 300));

  // On touch screens, keep the field being typed into in view once the keyboard has opened.
  const coarse = window.matchMedia("(pointer: coarse)");
  document.addEventListener("focusin", (e) => {
    const el = e.target;
    if (!coarse.matches || !(el instanceof HTMLElement) || !el.matches("input, textarea, select")) return;
    setTimeout(() => { if (document.activeElement === el) el.scrollIntoView({ block: "center", behavior: "smooth" }); }, 350);
  });

  // Phone card view of tables (class "cards-sm"): every cell gets the title of its column, shown next to the value, so a
  // record can be read without scrolling sideways. Runs again whenever Blazor re-renders a table.
  const labelTables = () => {
    for (const table of document.querySelectorAll("table.cards-sm")) {
      const headRow = table.tHead && table.tHead.rows[table.tHead.rows.length - 1];
      if (!headRow) continue;
      const titles = [];
      for (const th of headRow.cells) {
        const text = th.innerText.trim();
        for (let i = 0; i < (th.colSpan || 1); i++) titles.push(text);
      }
      for (const body of [...table.tBodies, table.tFoot].filter(Boolean)) {
        for (const row of body.rows) {
          let col = 0;
          for (const cell of row.cells) {
            const label = (cell.colSpan || 1) > 1 ? "" : (titles[col] || "");
            if (cell.getAttribute("data-label") !== label) cell.setAttribute("data-label", label);
            col += cell.colSpan || 1;
          }
        }
      }
    }
  };
  let pending = false;
  const schedule = () => {
    if (pending) return;
    pending = true;
    requestAnimationFrame(() => { pending = false; labelTables(); markCurrent(); });
  };
  new MutationObserver(schedule).observe(document, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ["class"] });
  document.addEventListener("DOMContentLoaded", schedule);

  // List + form screens (contacts, articles, assets) stack on phones: tapping a record to edit it scrolls to its form.
  document.addEventListener("click", (e) => {
    const row = e.target instanceof Element && e.target.closest(".split tr.clickable");
    if (!row) return;
    const split = row.closest(".split");
    const form = split && split.querySelector(":scope > [data-edit-form]");
    if (!form || form.getBoundingClientRect().top < row.getBoundingClientRect().bottom) return;
    setTimeout(() => form.scrollIntoView({ block: "start", behavior: "smooth" }), 120);
  });

  // The current screen is announced to screen readers, not only coloured.
  const markCurrent = () => {
    for (const a of document.querySelectorAll(".sidenav a, .topnav a, .bottomnav a")) {
      if (a.classList.contains("active")) { if (a.getAttribute("aria-current") !== "page") a.setAttribute("aria-current", "page"); }
      else if (a.hasAttribute("aria-current")) a.removeAttribute("aria-current");
    }
  };

  // Connection state: phones lose the network in lifts and tunnels. Show it, and reconnect as soon as the network or
  // the tab comes back instead of waiting for the next automatic retry.
  const online = () => {
    root.classList.toggle("is-offline", !navigator.onLine);
    if (navigator.onLine) tryReconnect();
  };
  const tryReconnect = () => {
    const modal = document.getElementById("components-reconnect-modal");
    if (modal && modal.offsetParent !== null && window.Blazor && typeof window.Blazor.reconnect === "function") {
      window.Blazor.reconnect().catch(() => {});
    }
  };
  window.addEventListener("online", online);
  window.addEventListener("offline", online);
  document.addEventListener("visibilitychange", () => { if (document.visibilityState === "visible") tryReconnect(); });
  online();
})();
