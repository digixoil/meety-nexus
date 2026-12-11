import { ringTones, type Client, type Ringing, type RingTone } from '../app';
import { toneNames } from './texts';
import { useAction } from './useAction';

export function RingingSettings({
  client,
  ringing,
  connected,
}: {
  client: Client;
  ringing: Ringing;
  connected: boolean;
}) {
  const { problem, run } = useAction();

  return (
    <section className="card" aria-labelledby="ringing">
      <h2 id="ringing">Ringing</h2>
      <label className="line">
        <input
          type="checkbox"
          checked={ringing.sound}
          disabled={!connected}
          onChange={({ target }) => void run(() => client.changeRinging({ sound: target.checked }))}
        />
        Sound for incoming calls
      </label>
      <div className="line">
        <label>
          Tone
          <select
            value={ringing.tone}
            disabled={!connected || !ringing.sound}
            onChange={({ target }) => {
              const tone = target.value as RingTone;
              void client.previewTone(tone);
              void run(() => client.changeRinging({ tone }));
            }}
          >
            {ringTones.map((tone) => (
              <option key={tone} value={tone}>
                {toneNames[tone]}
              </option>
            ))}
          </select>
        </label>
        <button disabled={!ringing.sound} onClick={() => void client.previewTone(ringing.tone)}>
          Play
        </button>
      </div>
      <p className="problem" role="alert">
        {problem}
      </p>
    </section>
  );
}
