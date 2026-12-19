import { describe, expect, it } from 'vitest';
import { playerQualities } from './quality';

describe('playerQualities', () => {
  it('ohne Grenze alle Stufen, Original zuerst', () => {
    expect(playerQualities(null)).toEqual(['original', '2160p', '1080p', '720p', '480p']);
    expect(playerQualities(undefined)).toEqual(['original', '2160p', '1080p', '720p', '480p']);
  });

  it('mit Grenze aus den Einstellungen nur diese und darunter', () => {
    expect(playerQualities('1080p')).toEqual(['1080p', '720p', '480p']);
    expect(playerQualities('480p')).toEqual(['480p']);
  });

  it('unbekannter Wert gilt wie keine Grenze', () => {
    expect(playerQualities('8k')).toEqual(['original', '2160p', '1080p', '720p', '480p']);
  });
});
