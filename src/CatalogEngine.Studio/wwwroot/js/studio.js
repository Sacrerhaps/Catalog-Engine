// Catalog Engine Studio: small progressive enhancements. Every page works without this file.
(function () {
  "use strict";

  // Forms and buttons with data-confirm ask first.
  document.addEventListener("submit", function (event) {
    var form = event.target;
    var submitter = event.submitter;
    var message = (submitter && submitter.getAttribute("data-confirm")) || form.getAttribute("data-confirm");
    if (message && !window.confirm(message)) {
      event.preventDefault();
    }
  });

  var review = document.querySelector("[data-review]");
  if (review) {
    setUpReview(review);
  }

  var highlight = document.querySelector("[data-scroll-to-highlight] .highlight");
  if (highlight && highlight.scrollIntoView) {
    window.addEventListener("load", function () {
      highlight.scrollIntoView({ block: "center" });
    });
  }

  function setUpReview(form) {
    var rows = Array.prototype.slice.call(form.querySelectorAll("[data-row]"));
    var tabs = Array.prototype.slice.call(form.querySelectorAll("[data-tab]")).filter(function (el) { return el.tagName === "BUTTON"; });
    var text = form.querySelector("[data-filter-text]");
    var flag = form.querySelector("[data-filter-flag]");
    var counter = form.querySelector("[data-selected-count]");
    var empty = form.querySelector("[data-empty]");
    var active = null;

    function inTab(row) {
      if (active === "flagged") {
        return row.getAttribute("data-held") === "1";
      }
      return row.getAttribute("data-tab") === active;
    }

    function matches(row) {
      var query = (text.value || "").trim().toLowerCase();
      if (query && row.getAttribute("data-text").indexOf(query) < 0) {
        return false;
      }
      var wanted = flag.value;
      if (!wanted) {
        return true;
      }
      return (" " + row.getAttribute("data-flags") + " ").indexOf(" " + wanted + " ") >= 0;
    }

    function refresh() {
      var shown = 0;
      rows.forEach(function (row) {
        var visible = inTab(row) && matches(row);
        row.hidden = !visible;
        if (visible) { shown++; }
      });
      empty.hidden = shown !== 0;
      tabs.forEach(function (tab) {
        var on = tab.getAttribute("data-tab") === active;
        tab.classList.toggle("on", on);
        tab.setAttribute("aria-selected", on ? "true" : "false");
      });
      var selected = form.querySelectorAll("input[name=ids]:checked").length;
      counter.textContent = counter.getAttribute("data-template").replace("#", String(selected));
    }

    tabs.forEach(function (tab) {
      tab.addEventListener("click", function () {
        active = tab.getAttribute("data-tab");
        refresh();
      });
    });
    text.addEventListener("input", refresh);
    flag.addEventListener("change", refresh);
    form.addEventListener("change", function (event) {
      if (event.target.name === "ids") { refresh(); }
    });
    form.querySelectorAll("[data-select]").forEach(function (button) {
      button.addEventListener("click", function () {
        var on = button.getAttribute("data-select") === "visible";
        // Held changes are selected in bulk only where a person is looking at them on purpose: the Flagged tab, or
        // a filter on one flag. Elsewhere "select all shown" leaves them as they are.
        var heldToo = active === "flagged" || (flag.value !== "" && flag.value !== "none");
        rows.forEach(function (row) {
          var box = row.querySelector("input[name=ids]");
          var held = row.getAttribute("data-held") === "1";
          if (!row.hidden && box && !box.disabled && (!on || !held || heldToo)) { box.checked = on; }
        });
        refresh();
      });
    });

    // Open on the first tab that has something in it.
    var first = tabs.filter(function (tab) {
      return Number(tab.querySelector(".count").textContent) > 0;
    })[0] || tabs[0];
    active = first.getAttribute("data-tab");
    form.classList.add("js");
    refresh();
  }
})();
