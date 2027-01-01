import { NavLink } from 'react-router-dom';
import { House, Music2, Monitor, Folder, Settings } from 'lucide-react';
import { useText } from '../stores/preferences';

const tabs = [
  { to: '/', label: ['Главная', 'Home'], Icon: House },
  { to: '/media', label: ['Медиа', 'Media'], Icon: Music2 },
  { to: '/desktop', label: ['Экран', 'Screen'], Icon: Monitor },
  { to: '/files', label: ['Файлы', 'Files'], Icon: Folder },
  { to: '/settings', label: ['Настройки', 'Settings'], Icon: Settings },
] as const;

export function BottomNavigation() {
  const t = useText();
  return (
    <nav className="bottom-nav" aria-label={t('Навигация', 'Navigation')}>
      {tabs.map(({ to, label, Icon }) => (
        <NavLink key={to} to={to} end={to === '/'} className={({ isActive }) => (isActive ? 'active' : '')}>
          <Icon size={22} />
          <span>{t(label[0], label[1])}</span>
        </NavLink>
      ))}
    </nav>
  );
}
