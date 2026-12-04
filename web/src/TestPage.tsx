import { useState } from 'react';
import { useLayout, type Layout } from './layout';
import type { Sources } from './opsModel';
import type { Board } from './sessionBoard';
import { BackLink, Button, Panel, SectionTitle, SettingsFrame } from './SettingsParts';
import { testApi, useTestState, type Simulation, type TestState } from './testApi';
import './settings-home.css';
import './settings-test.css';

/**
 * The Test page, at /settings/test (#34): the test mode switch, the scenarios and every single simulation the server
 * offers, grouped by area and source, and Reset. What the board stream last sent is passed in, so the page follows a switch or an event made
 * in any window. No board from Design yet: built from the Settings patterns, and flagged for the walk.
 */
export function TestPage({ testMode, board, sources }: { testMode: boolean; board: Board | null; sources: Sources | null }) {
  const layout = useLayout();
  const { state, failed, reload } = useTestState([testMode, board, sources]);
  const [error, setError] = useState<string | null>(null);

  if (!state) {
    return (
      <p className="set-loading" role={failed ? 'alert' : undefined}>
        {failed ? 'Wren couldn’t read what it can simulate. It tries again when you reload.' : 'Reading the simulations…'}
      </p>
    );
  }

  /** Runs a call to the server, then reads the catalog again; a failure is said once, on the page. */
  const run = async (call: () => Promise<unknown>) => {
    setError(null);
    try {
      await call();
    } catch {
      setError('Wren couldn’t do that. The simulated board may have changed; try again.');
    }
    reload();
  };

  return (
    <TestView
      state={state}
      layout={layout}
      error={error}
      onMode={(on) => run(() => testApi.setMode(on))}
      onFire={(id) => run(() => testApi.fire(id))}
      onReset={() => run(testApi.reset)}
      onPlay={(id) => run(() => testApi.play(id))}
      onStop={() => run(testApi.stop)}
    />
  );
}

export interface TestViewProps {
  state: TestState;
  layout: Layout;
  error?: string | null;
  onMode: (on: boolean) => void;
  onFire: (id: string) => void;
  onReset: () => void;
  onPlay: (id: string) => void;
  onStop: () => void;
}

/** The Test page drawn from a catalog. */
export function TestView({ state, layout, error = null, onMode, onFire, onReset, onPlay, onStop }: TestViewProps) {
  const on = state.testMode;
  const playing = state.playing;
  const size = layout === 'strip' ? 'large' : 'normal';
  return (
    <SettingsFrame narrow>
      <BackLink href="/settings">Settings</BackLink>
      <div className="sh-header">
        <h1 className="sh-title">Test</h1>
        <span className="sh-sub">See Ops working on simulated data, without waiting for the real thing to happen.</span>
      </div>
      {error && (
        <p className="sh-error" role="alert">
          {error}
        </p>
      )}

      <Panel className="st-mode">
        <div className="st-mode-text">
          <span className="st-mode-title">Test mode</span>
          <span className="sh-sub">
            {on
              ? 'On. Ops shows simulated data only, in every window. The real board carries on and comes back when you turn this off.'
              : 'Off. Ops shows real data. Turn it on to swap every window to a simulated board.'}
          </span>
        </div>
        <button type="button" role="switch" aria-checked={on} aria-label="Test mode" className="st-switch" data-size={size} onClick={() => onMode(!on)}>
          <span className="st-switch-track" aria-hidden="true">
            <span className="st-switch-knob" />
          </span>
          {on ? 'On' : 'Off'}
        </button>
      </Panel>

      {state.areas.map((area) => (
        <section key={area.id} className="sh-section" aria-label={`${area.name} simulations`}>
          <SectionTitle title={area.name} />
          {area.groups.length === 0 && area.scenarios.length === 0 && <p className="st-empty">Nothing to simulate in {area.name} yet.</p>}
          {area.scenarios.length > 0 && (
            <Panel className="st-group" label={`${area.name} scenarios`}>
              <h3 className="st-group-title">Scenarios</h3>
              <ul className="st-scenarios">
                {area.scenarios.map((scenario) => {
                  const current = playing?.id === scenario.id ? playing : null;
                  return (
                    <li key={scenario.id} className="st-scenario" aria-current={current ? 'true' : undefined}>
                      <div className="st-scenario-text">
                        <span className="st-scenario-name">{scenario.label}</span>
                        <span className="sh-sub">{scenario.about}</span>
                        {current && (
                          <span className="st-progress">
                            <span role="status">
                              Playing: step {current.step} of {current.steps}
                            </span>
                            <progress value={current.step} max={current.steps} aria-label={`${scenario.label} progress`} />
                          </span>
                        )}
                      </div>
                      {current ? (
                        <Button size={size} aria-label={`Stop ${scenario.label}`} onClick={onStop}>
                          Stop
                        </Button>
                      ) : (
                        <Button size={size} disabled={!on} title={on ? undefined : TURN_ON} aria-label={`Play ${scenario.label}`} onClick={() => onPlay(scenario.id)}>
                          Play
                        </Button>
                      )}
                    </li>
                  );
                })}
              </ul>
            </Panel>
          )}
          {area.groups.map((group) => (
            <Panel key={group.name} className="st-group" label={group.name}>
              <h3 className="st-group-title">{group.name}</h3>
              <div className="st-buttons">
                {group.events.map((simulation) => (
                  <Button
                    key={simulation.id}
                    size={size}
                    disabled={!on || !simulation.available}
                    title={whyDisabled(simulation, on)}
                    onClick={() => onFire(simulation.id)}
                  >
                    {simulation.label}
                  </Button>
                ))}
              </div>
            </Panel>
          ))}
        </section>
      ))}

      <div className="st-reset">
        <Button kind="ghost" size={size} disabled={!on} title={on ? undefined : TURN_ON} onClick={onReset}>
          Reset
        </Button>
        <span className="sh-sub">Clears the simulated board to empty, and stops a playing scenario.</span>
      </div>
    </SettingsFrame>
  );
}

const TURN_ON = 'Turn test mode on first';

/** Why a button can't be pressed, for its tooltip: test mode is off, or it can't apply to the board as it stands. */
function whyDisabled(simulation: Simulation, on: boolean): string | undefined {
  if (!on) return TURN_ON;
  return simulation.available ? undefined : (simulation.unavailable ?? 'Can’t apply right now');
}
