'use client';
// G-1 / G-3 (oficio UX, ola 3, equipo N) — ⌘K, the shortcuts and their «?» sheet in Recepción; what each command and
// key does lives in `lib/commands.ts`. At every width (defecto 23): at 360 px the trigger is an icon with its name.
import { useEffect, useRef, useState } from 'react';
import useSWR from 'swr';
import { ExternalLink, Keyboard, LayoutGrid, Search } from 'lucide-react';
import { Button } from './ui/button';
import {
  Command,
  CommandDialog,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
  CommandShortcut,
} from './ui/command';
import { Kbd } from './ui/kbd';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from './ui/sheet';
import { Switch } from './ui/switch';
import { fetcher, type Me } from '@/lib/api';
import {
  COMPOSER,
  OPEN_SHORTCUTS_EVENT,
  ROW,
  SHORTCUTS,
  SINGLE_KEY_STORAGE_KEY,
  nextRow,
  recepcionCommands,
  recepcionShortcut,
  type Command as PaletteCommand,
} from '@/lib/commands';

const GROUPS = [
  ['go', 'Ir a'],
  ['hospital', 'Hospital'],
  ['help', 'Ayuda'],
] as const;

function readSingleKeys() {
  try {
    return window.localStorage.getItem(SINGLE_KEY_STORAGE_KEY) !== 'off';
  } catch {
    return true;
  }
}
function writeSingleKeys(on: boolean) {
  try {
    if (on) window.localStorage.removeItem(SINGLE_KEY_STORAGE_KEY);
    else window.localStorage.setItem(SINGLE_KEY_STORAGE_KEY, 'off');
  } catch {
    // Storage refused: the switch holds for this page only.
  }
}

/**
 * The one `keydown` listener: ⌘/Ctrl+K toggles the palette, and the single keys of `lib/commands.ts` act. At every
 * width (defecto 23): a phone with a keyboard — or a tablet with one — gets the same keys; the visible trigger is the
 * way in without one.
 */
export function paletteKeyDown(
  event: KeyboardEvent,
  palette: { isOpen: () => boolean; toggle: () => void; openSheet: () => void },
) {
  if (event.key.toLowerCase() === 'k' && (event.metaKey || event.ctrlKey) && !event.altKey) {
    // Never over another dialog: the palette is not a way out of one.
    if (!palette.isOpen() && document.querySelector("[role='dialog'], [role='alertdialog']"))
      return;
    event.preventDefault();
    palette.toggle();
    return;
  }
  const id = recepcionShortcut(event, readSingleKeys());
  if (id === 'help') {
    event.preventDefault();
    palette.openSheet();
  } else if (id === 'composer') {
    const composer = document.querySelector<HTMLTextAreaElement>(COMPOSER);
    if (!composer || composer.disabled) return;
    event.preventDefault();
    composer.focus();
  } else if (id === 'nextRow' || id === 'previousRow') {
    const row = nextRow(
      Array.from(document.querySelectorAll<HTMLElement>(ROW)),
      document.activeElement,
      id === 'nextRow' ? 1 : -1,
    );
    if (!row) return;
    event.preventDefault();
    row.focus();
    row.scrollIntoView?.({ block: 'nearest' });
  }
}

export function CommandPalette({
  me,
  view,
  onNavigate,
}: {
  me: Me | undefined;
  view: string;
  onNavigate: (view: string) => void;
}) {
  const [open, setOpen] = useState(false);
  const [sheet, setSheet] = useState(false);
  const [term, setTerm] = useState('');
  const [singleKeys, setSingleKeys] = useState(true);
  const trigger = useRef<HTMLButtonElement>(null);
  const openRef = useRef(open);
  useEffect(() => {
    openRef.current = open;
  }, [open]);
  // The connection is read only while the palette is open (as `hospital-connection.tsx` does on its view).
  const { data: connection } = useSWR<{ hospitalUrl?: string }>(
    open ? '/hospital/connection' : null,
    fetcher,
  );
  const commands = recepcionCommands(me, view, term, connection?.hospitalUrl);

  useEffect(() => {
    const openSheet = () => {
      setSingleKeys(readSingleKeys());
      setSheet(true);
    };
    const onKeyDown = (event: KeyboardEvent) =>
      paletteKeyDown(event, {
        isOpen: () => openRef.current,
        toggle: () => {
          setTerm('');
          setOpen((previous) => !previous);
        },
        openSheet,
      });
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener(OPEN_SHORTCUTS_EVENT, openSheet);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener(OPEN_SHORTCUTS_EVENT, openSheet);
    };
  }, []);

  const choose = (command: PaletteCommand) => {
    setOpen(false);
    if (command.run === 'shortcuts')
      requestAnimationFrame(() => window.dispatchEvent(new Event(OPEN_SHORTCUTS_EVENT)));
    else if (command.run) onNavigate(command.run);
    else if (command.href) window.open(command.href, '_blank', 'noopener,noreferrer');
  };

  if (!me) return null;
  return (
    <>
      <Button
        ref={trigger}
        type="button"
        variant="outline"
        size="sm"
        data-command-trigger
        aria-label="Buscar"
        className="size-11 px-0 text-muted-foreground pointer-coarse:h-11 md:h-8 md:w-auto md:px-3"
        onClick={() => {
          setTerm('');
          setOpen(true);
        }}
      >
        <Search aria-hidden="true" />
        <span className="hidden md:inline">Buscar</span>
        <Kbd aria-hidden="true" className="hidden md:inline-flex">
          ⌘K
        </Kbd>
      </Button>
      <CommandDialog
        open={open}
        onOpenChange={setOpen}
        title="Ir a"
        description="Vistas de Recepción y páginas de Hospital. No busca pacientes."
      >
        <Command shouldFilter={false}>
          <CommandInput value={term} onValueChange={setTerm} placeholder="Ir a…" />
          <CommandList>
            <CommandEmpty>Nada coincide con lo escrito.</CommandEmpty>
            {GROUPS.map(([group, heading]) => {
              const items = commands.filter((c) => c.group === group);
              return items.length === 0 ? null : (
                <CommandGroup key={group} heading={heading}>
                  {items.map((c) => (
                    <CommandItem
                      key={c.id}
                      value={c.id}
                      data-command={c.id}
                      onSelect={() => choose(c)}
                    >
                      {c.href ? (
                        <ExternalLink />
                      ) : c.run === 'shortcuts' ? (
                        <Keyboard />
                      ) : (
                        <LayoutGrid />
                      )}
                      {c.label}
                      {c.href && <span className="sr-only"> (se abre en otra pestaña)</span>}
                      {c.shortcut && <CommandShortcut>{c.shortcut}</CommandShortcut>}
                    </CommandItem>
                  ))}
                </CommandGroup>
              );
            })}
          </CommandList>
        </Command>
      </CommandDialog>
      <ShortcutsSheet
        open={sheet}
        onOpenChange={setSheet}
        singleKeys={singleKeys}
        onSingleKeys={(on) => {
          writeSingleKeys(on);
          setSingleKeys(on);
        }}
      />
    </>
  );
}

export function ShortcutsSheet({
  open,
  onOpenChange,
  singleKeys,
  onSingleKeys,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  singleKeys: boolean;
  onSingleKeys: (on: boolean) => void;
}) {
  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent side="right" className="w-full sm:max-w-md">
        <SheetHeader>
          <SheetTitle>Atajos de teclado</SheetTitle>
          <SheetDescription>
            Ninguno envía: ⌘Intro sigue siendo enviar desde el mensaje.
          </SheetDescription>
        </SheetHeader>
        <dl data-shortcuts-list className="flex flex-col divide-y px-4">
          {SHORTCUTS.map((s) => (
            <div
              key={s.id}
              data-shortcut={s.id}
              data-off={(s.id !== 'palette' && !singleKeys) || undefined}
              className="flex items-center justify-between gap-4 py-2.5 data-off:opacity-50"
            >
              <dt className="text-sm">{s.label}</dt>
              <dd className="flex gap-1">
                {s.keys.map((k) => (
                  <Kbd key={k}>{k}</Kbd>
                ))}
              </dd>
            </div>
          ))}
        </dl>
        <div className="mt-auto flex items-start justify-between gap-4 border-t px-4 pt-4 pb-6">
          <label htmlFor="single-key-shortcuts" className="flex flex-col gap-0.5 text-sm">
            <span className="font-medium">Atajos de una tecla</span>
            <span className="text-muted-foreground">
              J, K, / y ?. Apágalos si los pulsas sin querer o usas un lector de pantalla.
            </span>
          </label>
          <Switch id="single-key-shortcuts" checked={singleKeys} onCheckedChange={onSingleKeys} />
        </div>
      </SheetContent>
    </Sheet>
  );
}
