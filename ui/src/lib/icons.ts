// Built-in icon names from PROTOCOL.md mapped to Lucide icons (a few drawn by hand in CustomIcon).

import type { Component } from 'svelte';
import Mic from '@lucide/svelte/icons/mic';
import MicOff from '@lucide/svelte/icons/mic-off';
import Play from '@lucide/svelte/icons/play';
import Pause from '@lucide/svelte/icons/pause';
import Square from '@lucide/svelte/icons/square';
import SkipBack from '@lucide/svelte/icons/skip-back';
import SkipForward from '@lucide/svelte/icons/skip-forward';
import Volume2 from '@lucide/svelte/icons/volume-2';
import VolumeX from '@lucide/svelte/icons/volume-x';
import Volume1 from '@lucide/svelte/icons/volume-1';
import Headphones from '@lucide/svelte/icons/headphones';
import Code from '@lucide/svelte/icons/code';
import Globe from '@lucide/svelte/icons/globe';
import SquareTerminal from '@lucide/svelte/icons/square-terminal';
import Folder from '@lucide/svelte/icons/folder';
import FolderOpen from '@lucide/svelte/icons/folder-open';
import ArrowLeft from '@lucide/svelte/icons/arrow-left';
import House from '@lucide/svelte/icons/house';
import Scissors from '@lucide/svelte/icons/scissors';
import Monitor from '@lucide/svelte/icons/monitor';
import Lock from '@lucide/svelte/icons/lock';
import Moon from '@lucide/svelte/icons/moon';
import Power from '@lucide/svelte/icons/power';
import Hammer from '@lucide/svelte/icons/hammer';
import Search from '@lucide/svelte/icons/search';
import GitBranch from '@lucide/svelte/icons/git-branch';
import Download from '@lucide/svelte/icons/download';
import Upload from '@lucide/svelte/icons/upload';
import Save from '@lucide/svelte/icons/save';
import Settings from '@lucide/svelte/icons/settings';
import Timer from '@lucide/svelte/icons/timer';
import Camera from '@lucide/svelte/icons/camera';
import CameraOff from '@lucide/svelte/icons/camera-off';
import MessageSquare from '@lucide/svelte/icons/message-square';
import Mail from '@lucide/svelte/icons/mail';
import Calendar from '@lucide/svelte/icons/calendar';
import Star from '@lucide/svelte/icons/star';
import Zap from '@lucide/svelte/icons/zap';
import Cpu from '@lucide/svelte/icons/cpu';
import Gpu from '@lucide/svelte/icons/gpu';

/** Icons Lucide doesn't have (brands, play/pause) are drawn by CustomIcon. */
export const CUSTOM_ICONS = ['playPause', 'discord', 'spotify'] as const;

export type IconComponent = Component<{ size?: number | string; strokeWidth?: number | string; class?: string }>;

export const BUILTIN_ICONS: Record<string, IconComponent> = {
  mic: Mic,
  micOff: MicOff,
  play: Play,
  pause: Pause,
  stop: Square,
  previous: SkipBack,
  next: SkipForward,
  speaker: Volume2,
  speakerOff: VolumeX,
  headphones: Headphones,
  volumeUp: Volume2,
  volumeDown: Volume1,
  code: Code,
  globe: Globe,
  terminal: SquareTerminal,
  folder: Folder,
  folderOpen: FolderOpen,
  back: ArrowLeft,
  home: House,
  screenshot: Scissors,
  desktop: Monitor,
  lock: Lock,
  sleep: Moon,
  power: Power,
  build: Hammer,
  search: Search,
  git: GitBranch,
  download: Download,
  upload: Upload,
  save: Save,
  settings: Settings,
  timer: Timer,
  camera: Camera,
  cameraOff: CameraOff,
  chat: MessageSquare,
  mail: Mail,
  calendar: Calendar,
  star: Star,
  bolt: Zap,
  cpu: Cpu,
  gpu: Gpu,
} as Record<string, IconComponent>;

export type IconKind = 'builtin' | 'custom' | 'image' | 'text';

export function iconKind(icon: string): IconKind {
  if (Object.prototype.hasOwnProperty.call(BUILTIN_ICONS, icon)) return 'builtin';
  if ((CUSTOM_ICONS as readonly string[]).includes(icon)) return 'custom';
  if (/^(data:|https:)/i.test(icon)) return 'image';
  return 'text';
}

/** "Off" variant for a toggle that is on (mic → micOff, camera → cameraOff, speaker → speakerOff). */
export function offVariant(icon: string | undefined): string | undefined {
  if (!icon) return undefined;
  const off = `${icon}Off`;
  return iconKind(off) === 'builtin' ? off : undefined;
}
