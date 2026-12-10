/** What the client needs from the place it runs in. */
export interface Platform {
  /** A suggestion; the person can change it. */
  readonly deviceName: string;
  /** Whether somebody can see the page. */
  isVisible(): boolean;
  onVisible(listener: () => void): () => void;
  /** Whether this page only waits for a meeting, to become it. */
  readonly becomesMeeting: boolean;
  /** Opens such a page beside this one. Browsers allow it only directly in a click; if one refuses,
   * the link to the meeting remains. Returns what closes the page again. */
  openMeetingPage(): () => void;
  /** Shows the meeting in place of this page. */
  enter(link: string): void;
  /** Closes this page. */
  leave(): void;
}
