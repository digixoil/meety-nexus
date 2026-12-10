import { render, screen } from '@testing-library/react';
import { App } from './App';

test('shows the name', () => {
  render(<App />);
  expect(screen.getByRole('heading', { name: 'Meety Nexus' })).toBeInTheDocument();
});
