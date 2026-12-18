import {
  CalendarPlus,
  ChevronLeft,
  History,
  Info,
  MonitorSmartphone,
  Moon,
  Phone,
  PhoneIncoming,
  PhoneMissed,
  PhoneOutgoing,
  Search,
  Settings,
  SquareArrowOutUpRight,
  Star,
  Sun,
  Users,
  Video,
  type LucideIcon,
} from 'lucide-react';

/** The icons of the client, from Lucide. The style sheet sets their size and line. */
const icons = {
  users: Users,
  history: History,
  devices: MonitorSmartphone,
  settings: Settings,
  sun: Sun,
  moon: Moon,
  search: Search,
  audio: Phone,
  video: Video,
  calendar: CalendarPlus,
  star: Star,
  outgoing: PhoneOutgoing,
  incoming: PhoneIncoming,
  missed: PhoneMissed,
  info: Info,
  back: ChevronLeft,
  external: SquareArrowOutUpRight,
} satisfies Record<string, LucideIcon>;

export type IconName = keyof typeof icons;

export function Icon({ name }: { name: IconName }) {
  const Shown = icons[name];
  return <Shown className="symbol" aria-hidden="true" />;
}
