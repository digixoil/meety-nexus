import { useEffect, useState } from 'react';
import { themes, useShownTheme, type Theme } from '@meety-labs/ui';

export { themes, type Theme };

const key = 'nexus.theme';

/** Only this browser: other devices may sit in other light. */
function stored(): Theme {
  try {
    return themes.find((theme) => theme === localStorage.getItem(key)) ?? 'system';
  } catch {
    return 'system';
  }
}

/** The chosen theme and the one that is shown. The page follows it as a whole (`data-mn-theme` on
 * html; index.html starts with `system`, so that nothing flashes before the script runs). */
export function useTheme() {
  const [theme, setTheme] = useState(stored);
  const shown = useShownTheme(theme);

  useEffect(() => {
    document.documentElement.dataset.mnTheme = theme;
  }, [theme]);

  const choose = (chosen: Theme) => {
    setTheme(chosen);
    try {
      if (chosen === 'system') {
        localStorage.removeItem(key);
      } else {
        localStorage.setItem(key, chosen);
      }
    } catch {
      // Then it lasts until the page is closed.
    }
  };
  return { theme, shown, choose } as const;
}
