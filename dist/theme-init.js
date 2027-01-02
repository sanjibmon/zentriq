// Applies the chosen theme before the first paint (a file, not an inline script: the console's Content Security Policy
// allows only its own files). Same rules as src/app/theme.ts.
(function () {
  var choice = null;
  try { choice = localStorage.getItem('zq.theme'); } catch (e) { /* storage blocked */ }
  var dark = choice === 'dark' || (choice !== 'light' && window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches);
  document.documentElement.setAttribute('data-theme', dark ? 'dark' : 'light');
})();
