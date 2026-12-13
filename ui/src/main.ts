import './app.css';
import { mount } from 'svelte';
import App from './App.svelte';

// Pas de menu contextuel du navigateur, pas de zoom par Ctrl+molette : c'est une application, pas une page web.
window.addEventListener('contextmenu', (e) => {
  const t = e.target as HTMLElement;
  if (!t.closest('input, textarea')) e.preventDefault();
});
window.addEventListener('wheel', (e) => { if (e.ctrlKey) e.preventDefault(); }, { passive: false });

mount(App, { target: document.getElementById('app')! });
