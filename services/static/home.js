// Home page: the exercise picker, the cycle day, the plate and the screens. Both languages share every choice.
(function () {
  'use strict';

  var calm = window.matchMedia('(prefers-reduced-motion: reduce)');
  var dark = window.matchMedia('(prefers-color-scheme: dark)');

  function all(selector, change, root) { (root || document).querySelectorAll(selector).forEach(change); }
  function press(selector, test) {
    all(selector, function (button) { button.setAttribute('aria-pressed', String(Boolean(test(button)))); });
  }

  // A clip plays while it is on screen, unless the visitor paused it or prefers less motion.
  function bindClip(video) {
    var toggle = video.parentNode.querySelector('.toggle');
    var seen = false;
    video.stopped = calm.matches;
    video.sync = function () {
      if (video.stopped || !seen || document.hidden || !video.getAttribute('src')) video.pause();
      else video.play().catch(function () { /* The button still starts it. */ });
    };
    function reflect() {
      toggle.classList.toggle('playing', !video.paused);
      toggle.setAttribute('aria-label', video.paused ? toggle.dataset.play : toggle.dataset.pause);
    }
    video.addEventListener('play', reflect);
    video.addEventListener('pause', reflect);
    toggle.addEventListener('click', function () { video.stopped = !video.paused; video.sync(); });
    document.addEventListener('visibilitychange', video.sync);
    calm.addEventListener('change', function () { video.stopped = calm.matches; video.sync(); });
    new IntersectionObserver(function (entries) {
      seen = entries[entries.length - 1].isIntersecting;
      video.sync();
    }, { threshold: .15 }).observe(video);
  }

  function showMove(clip) {
    press('[data-clip]', function (button) { return button.dataset.clip === clip; });
    all('.moves', function (section) {
      var button = section.querySelector('[data-clip="' + clip + '"]');
      var base = 'assets/moves/' + clip + (dark.matches ? '-dusk' : '-day');
      var video = section.querySelector('.clip video');
      video.poster = base + '.webp';
      video.src = base + '.mp4';
      video.sync();
      section.querySelector('.told h3').textContent = button.querySelector('span').textContent;
      section.querySelector('.told p').textContent = button.dataset.tip;
    });
  }

  function showMuscle(muscle) {
    press('[data-pick]', function (button) { return button.dataset.pick === muscle; });
    all('.body-map', function (map) { map.dataset.muscle = muscle; });
    all('[data-shelf]', function (shelf) { shelf.hidden = shelf.dataset.shelf !== muscle; });
    showMove(document.querySelector('[data-shelf="' + muscle + '"] [data-clip]').dataset.clip);
  }

  // Where each muscle sits on the front and back drawings, as shares of the figure's box.
  var spots = [
    [['delts', .55, .33], ['delts', .92, .36], ['arms', .3, .32], ['arms', .97, .39], ['chest', .74, .37], ['core', .73, .46], ['quads', .5, .67], ['quads', .87, .67]],
    [['back', .5, .36], ['back', .5, .46], ['arms', .13, .31], ['arms', .88, .37], ['glutes', .34, .56], ['glutes', .66, .56], ['hams', .3, .67], ['hams', .68, .67]]
  ];
  function bindFigures() {
    all('.body-map', function (map) {
      all('.figure', function (figure) {
        var side = spots[Array.prototype.indexOf.call(map.children, figure)];
        figure.addEventListener('click', function (event) {
          var box = figure.getBoundingClientRect();
          function away(spot) {
            return Math.hypot(event.clientX - box.left - spot[1] * box.width, event.clientY - box.top - spot[2] * box.height);
          }
          showMuscle(side.slice().sort(function (a, b) { return away(a) - away(b); })[0][0]);
        });
      }, map);
    });
  }

  function showDay(day) {
    all('[data-days]', function (input) { input.value = day; });
    all('.ring28 circle', function (dot) { dot.classList.toggle('now', Number(dot.dataset.day) === day); });
    all('.month', function (section) {
      var current;
      all('[data-phase]', function (icon) { if (Number(icon.dataset.from) <= day) current = icon; }, section);
      all('[data-phase]', function (icon) { icon.hidden = icon !== current; }, section);
      section.querySelector('.phase').textContent = current.dataset.name;
      section.querySelector('.day-no b').textContent = day;
      var advice = section.querySelector('.advice');
      if (advice.textContent !== current.dataset.tip) advice.textContent = current.dataset.tip;
    });
  }

  function showPlate() {
    all('.plate', function (section) {
      var sum = 0;
      all('[data-kcal][aria-pressed="true"]', function (food) { sum += Number(food.dataset.kcal); }, section);
      section.querySelector('.dial b').textContent = sum.toLocaleString(section.closest('[lang]').lang);
      var value = section.querySelector('.value');
      value.style.strokeDasharray = sum / 20.8 + ' 100';
      value.style.opacity = sum ? 1 : 0;
    });
  }

  function bindShots() {
    all('.shots', function (section) {
      var list = section.querySelector('ul');
      all('[data-shot]', function (button) {
        button.addEventListener('click', function () {
          list.scrollTo({ left: list.clientWidth * button.dataset.shot, behavior: calm.matches ? 'auto' : 'smooth' });
        });
      }, section);
      list.addEventListener('scroll', function () {
        var index = Math.round(list.scrollLeft / list.clientWidth);
        all('[data-shot]', function (button) { button.setAttribute('aria-pressed', String(Number(button.dataset.shot) === index)); }, section);
      }, { passive: true });
    });
  }

  all('.front video', bindClip);
  all('[data-pick]', function (button) { button.addEventListener('click', function () { showMuscle(button.dataset.pick); }); });
  all('[data-clip]', function (button) { button.addEventListener('click', function () { showMove(button.dataset.clip); }); });
  all('[data-days]', function (input) { input.addEventListener('input', function () { showDay(Number(input.value)); }); });
  all('.ring28 circle', function (dot) { dot.addEventListener('click', function () { showDay(Number(dot.dataset.day)); }); });
  all('.plate', function (section, index, sections) {
    all('[data-kcal]', function (food, i) {
      food.addEventListener('click', function () {
        var on = food.getAttribute('aria-pressed') !== 'true';
        sections.forEach(function (other) { other.querySelectorAll('[data-kcal]')[i].setAttribute('aria-pressed', String(on)); });
        showPlate();
      });
    }, section);
  });
  bindFigures();
  bindShots();
  dark.addEventListener('change', function () { showMove(document.querySelector('[data-clip][aria-pressed="true"]').dataset.clip); });
  showMuscle('glutes');
  showDay(8);
  showPlate();
})();
