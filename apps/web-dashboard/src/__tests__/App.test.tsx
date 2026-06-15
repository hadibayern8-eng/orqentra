import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { orqentraLightTheme } from '@/theme/fluentTheme';

const minimalTheme = createLightTheme({ 10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff', 60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff', 110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff' });

describe('orqentraLightTheme', () => {
  it('exports a valid Fluent theme object', () => {
    expect(orqentraLightTheme).toBeDefined();
    expect(typeof orqentraLightTheme).toBe('object');
    expect(orqentraLightTheme.colorNeutralBackground1).toBe('#F8FAFC');
    expect(orqentraLightTheme.colorNeutralBackground2).toBe('#FFFFFF');
    expect(orqentraLightTheme.colorNeutralForeground1).toBe('#111827');
  });
});

describe('FluentProvider renders without crashing', () => {
  it('wraps children in a MemoryRouter context', () => {
    render(
      <FluentProvider theme={minimalTheme}>
        <MemoryRouter>
          <div data-testid="shell-root">Shell</div>
        </MemoryRouter>
      </FluentProvider>,
    );
    expect(screen.getByTestId('shell-root')).toBeInTheDocument();
  });
});
