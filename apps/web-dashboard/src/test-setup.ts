import '@testing-library/jest-dom';

// Fluent UI components (e.g. MessageBar) use ResizeObserver which jsdom does not implement.
if (typeof window !== 'undefined' && !window.ResizeObserver) {
  window.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}
