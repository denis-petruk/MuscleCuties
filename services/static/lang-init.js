// Runs in <head> without defer so the page language is set before first paint.
// Language is read from the URL, then the saved choice, then the browser; it is never written here.
(function () {
  'use strict';

  var lang = 'en';
  try {
    var requested = new URLSearchParams(window.location.search).get('lang');
    if (requested === 'ru' || requested === 'en') {
      lang = requested;
    } else {
      var saved = null;
      try {
        saved = window.localStorage.getItem('musclecuties_lang');
      } catch (error) {
        saved = null;
      }
      if (saved === 'ru' || saved === 'en') {
        lang = saved;
      } else {
        lang = (navigator.language || '').toLowerCase().indexOf('ru') === 0 ? 'ru' : 'en';
      }
    }
  } catch (error) {
    lang = 'en';
  }
  document.documentElement.lang = lang;
  document.documentElement.classList.add('js');
})();
