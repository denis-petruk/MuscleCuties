(function () {
  'use strict';

  var STORAGE_KEY = 'musclecuties_lang';

  function readSaved() {
    try {
      return localStorage.getItem(STORAGE_KEY);
    } catch (error) {
      return null;
    }
  }

  function save(lang) {
    try {
      localStorage.setItem(STORAGE_KEY, lang);
    } catch (error) {
      /* The preference is optional; private mode must not break the page. */
    }
  }

  function announce(active) {
    var status = document.getElementById('lang-status');
    if (!status) return;
    status.textContent = active === 'ru' ? 'Язык страницы: русский.' : 'Page language: English.';
  }

  function updateLanguageUrl(active) {
    try {
      var url = new URL(window.location.href);
      url.searchParams.set('lang', active);
      var hash = url.hash.slice(1);
      if (hash === 'content-en' || hash === 'content-ru' || /-(en|ru)$/.test(hash)) {
        var translated = hash.replace(/-(en|ru)$/, '-' + active);
        if (document.getElementById(translated)) url.hash = translated;
      }
      window.history.replaceState(window.history.state, '', url.href);
    } catch (error) {
      /* Some local file environments disallow history updates. */
    }
  }

  function setLanguage(lang, notify) {
    var active = lang === 'ru' ? 'ru' : 'en';

    document.documentElement.lang = active;

    var en = document.getElementById('content-en');
    var ru = document.getElementById('content-ru');
    if (en) en.classList.toggle('hidden', active !== 'en');
    if (ru) ru.classList.toggle('hidden', active !== 'ru');

    var buttons = [
      { element: document.getElementById('btn-en'), lang: 'en' },
      { element: document.getElementById('btn-ru'), lang: 'ru' }
    ];
    buttons.forEach(function (button) {
      if (!button.element) return;
      var selected = button.lang === active;
      button.element.classList.toggle('active', selected);
      button.element.setAttribute('aria-pressed', selected ? 'true' : 'false');
    });

    // Carry the selection between pages even when browser storage is unavailable.
    // The original relative href is kept in data-base-href, so every later switch rewrites it again.
    document.querySelectorAll('a[href]').forEach(function (link) {
      try {
        var base = link.getAttribute('data-base-href') || link.getAttribute('href');
        if (!base || base.charAt(0) !== '/' || base.charAt(1) === '/') return;
        link.setAttribute('data-base-href', base);
        var destination = new URL(base, window.location.href);
        if (destination.protocol === 'file:') {
          destination = new URL((destination.pathname.slice(1) || 'index') + '.html' +
            destination.search + destination.hash, window.location.href);
        }
        destination.searchParams.set('lang', active);
        link.setAttribute('href', destination.protocol === 'file:' ? destination.href : destination.pathname + destination.search + destination.hash);
      } catch (error) {
        /* Ignore malformed href values so language switching still persists. */
      }
    });

    if (notify) {
      updateLanguageUrl(active);
      announce(active);
    }
  }

  function initialLanguage() {
    var requested;
    try {
      requested = new URLSearchParams(window.location.search).get('lang');
    } catch (error) {
      requested = null;
    }
    if (requested === 'ru' || requested === 'en') return requested;

    var saved = readSaved();
    if (saved === 'ru' || saved === 'en') return saved;

    return (navigator.language || '').toLowerCase().indexOf('ru') === 0 ? 'ru' : 'en';
  }

  function bindLanguageButtons() {
    document.querySelectorAll('[data-lang]').forEach(function (button) {
      button.addEventListener('click', function () {
        var lang = button.getAttribute('data-lang');
        setLanguage(lang, true);
        // A detected language is not a choice; only an explicit click is saved.
        save(lang === 'ru' ? 'ru' : 'en');
      });
    });
  }

  // Copy the support address for visitors whose device has no mail client.
  function bindCopyButtons() {
    var buttons = document.querySelectorAll('.copy-email');
    if (!buttons.length || !navigator.clipboard || !navigator.clipboard.writeText) return;

    buttons.forEach(function (button) {
      var address = button.getAttribute('data-copy');
      if (!address) return;
      button.hidden = false;

      button.addEventListener('click', function () {
        navigator.clipboard.writeText(address).then(function () {
          button.setAttribute('data-copied', 'true');
          var status = button.parentNode && button.parentNode.querySelector('[data-copy-status]');
          var doneText = button.querySelector('.copy-done');
          if (status && doneText) status.textContent = doneText.textContent;
          window.clearTimeout(button._copyTimer);
          button._copyTimer = window.setTimeout(function () {
            button.removeAttribute('data-copied');
            if (status) status.textContent = '';
          }, 2200);
        }, function () {
          /* Clipboard refused: the mailto link above stays the way to reach us. */
        });
      });
    });
  }

  function whenSeen(element, notify, share) {
    if (!('IntersectionObserver' in window)) return notify(true);
    new IntersectionObserver(function (entries) {
      notify(entries[entries.length - 1].isIntersecting);
    }, { threshold: share === undefined ? .3 : share }).observe(element);
  }

  // Kittens rise and cards settle the first time they come into view.
  function bindStages() {
    document.querySelectorAll('.orbit circle').forEach(function (dot) {
      dot.style.transitionDelay = 200 + Array.prototype.indexOf.call(dot.parentNode.children, dot) * 28 + 'ms';
    });
    document.querySelectorAll('.art, .vault, .doc-hero, .four, .board section, .ways li').forEach(function (stage) {
      var kitten = stage.matches('.art, .vault, .doc-hero, .four');
      stage.classList.add(kitten ? 'stage' : 'reveal');
      whenSeen(stage, function (seen) { if (seen) stage.classList.add('in'); }, kitten ? .3 : .1);
    });
  }

  // Support: the chosen topic becomes the subject line, and today is marked in the week.
  function bindSupport() {
    document.querySelectorAll('.compose').forEach(function (card) {
      var link = card.querySelector('.primary-action');
      card.querySelectorAll('[data-topic]').forEach(function (chip, i, chips) {
        chip.addEventListener('click', function () {
          chips.forEach(function (other) { other.setAttribute('aria-pressed', String(other === chip)); });
          link.href = link.href.replace(/subject=[^&]*/, 'subject=' + encodeURIComponent('MuscleCuties: ' + chip.textContent));
        });
      });
    });
    document.querySelectorAll('.week').forEach(function (week) {
      week.children[(new Date().getDay() + 6) % 7].classList.add('today');
    });
  }

  // The contents card ticks off each section once its end has been on screen.
  function bindContents() {
    var wide = window.matchMedia('(min-width: 60.01rem)');
    var cards = Array.prototype.map.call(document.querySelectorAll('.contents'), function (card) {
      var links = Array.prototype.slice.call(card.querySelectorAll('a'));
      return { box: card, links: links, copy: card.parentNode.querySelector('.doc-copy'), heads: links.map(function (link) {
        return document.getElementById(link.getAttribute('href').slice(1));
      }) };
    });
    if (!cards.length) return;

    function mark() {
      cards.forEach(function (card) {
        if (!card.copy.offsetParent) return;
        var current = 0;
        card.heads.forEach(function (head, i) {
          var next = card.heads[i + 1];
          var end = next ? next.getBoundingClientRect().top : card.copy.getBoundingClientRect().bottom;
          if (end < window.innerHeight * .9) card.links[i].classList.add('read');
          if (head.getBoundingClientRect().top < window.innerHeight * .4) current = i;
        });
        card.links.forEach(function (link, i) {
          if (i === current) link.setAttribute('aria-current', 'true');
          else link.removeAttribute('aria-current');
        });
        card.box.querySelector('.finished').hidden = Boolean(card.box.querySelector('a:not(.read)'));
      });
    }
    function fit() { cards.forEach(function (card) { card.box.open = wide.matches; }); mark(); }
    window.addEventListener('scroll', mark, { passive: true });
    wide.addEventListener('change', fit);
    document.querySelectorAll('[data-lang]').forEach(function (button) { button.addEventListener('click', mark); });
    fit();
  }

  function bindScreens() {
    var dialog = document.querySelector('.enlarged');
    if (!dialog || !dialog.showModal) return;
    document.querySelectorAll('.phone').forEach(function (link) {
      link.addEventListener('click', function (event) {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        var picture = link.querySelector('picture').cloneNode(true);
        picture.querySelector('img').loading = 'eager';
        dialog.setAttribute('aria-label', picture.querySelector('img').alt);
        dialog.appendChild(picture);
        dialog.showModal();
      });
    });
    dialog.addEventListener('click', function (event) {
      if (event.target === dialog) dialog.close();
    });
    dialog.addEventListener('close', function () {
      dialog.querySelector('picture').remove();
    });
  }

  window.setLanguage = setLanguage;

  function start() {
    bindLanguageButtons();
    bindCopyButtons();
    bindStages();
    bindContents();
    bindSupport();
    bindScreens();
    setLanguage(initialLanguage());
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', start);
  } else {
    start();
  }
})();
