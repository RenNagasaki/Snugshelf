import { describe, expect, it } from 'vitest';
import { compareVersions, entryState, inspectionTrust, isHttpsUrl, isSha256 } from './model';
import { repositoryEntry, signedFingerprint, unknownFingerprint, validSha256 } from './testInstall';

describe('install model', () => {
  it('names the trusted key, else its fingerprint; an untrusted key by fingerprint; no key as unsigned', () => {
    expect(inspectionTrust({ trust: 'signed', keyFingerprint: signedFingerprint, keyName: 'Example key' })).toEqual({ kind: 'signedBy', key: 'Example key' });
    expect(inspectionTrust({ trust: 'signed', keyFingerprint: signedFingerprint, keyName: null })).toEqual({ kind: 'signedBy', key: signedFingerprint });
    expect(inspectionTrust({ trust: 'unsigned', keyFingerprint: unknownFingerprint, keyName: null })).toEqual({ kind: 'unknownKey', fingerprint: unknownFingerprint });
    expect(inspectionTrust({ trust: 'unsigned', keyFingerprint: null, keyName: null })).toEqual({ kind: 'unsigned' });
  });

  it('accepts a SHA-256 of exactly 64 hex characters and only https URLs', () => {
    expect(isSha256(validSha256)).toBe(true);
    expect(isSha256(` ${validSha256.toUpperCase()} `)).toBe(true);
    expect(isSha256(validSha256.slice(1))).toBe(false);
    expect(isSha256(`${validSha256.slice(1)}g`)).toBe(false);
    expect(isHttpsUrl('https://example.org/a.snugaddon')).toBe(true);
    expect(isHttpsUrl('http://example.org/a.snugaddon')).toBe(false);
    expect(isHttpsUrl('example.org/a.snugaddon')).toBe(false);
  });

  it('orders versions by semantic version precedence', () => {
    expect(compareVersions('1.10.0', '1.9.0')).toBe(1);
    expect(compareVersions('1.4.0', '1.4.0+build.7')).toBe(0);
    expect(compareVersions('2.0.0-rc.1', '2.0.0')).toBe(-1);
    expect(compareVersions('2.0.0-rc.2', '2.0.0-rc.10')).toBe(-1);
    expect(compareVersions('2.0.0-alpha', '2.0.0-1')).toBe(1);
    expect(compareVersions('2.0.0-rc.1', '2.0.0-rc')).toBe(1);
    expect(compareVersions('1.x', '1.0')).toBeNull();
  });

  it('marks entries as new, update, installed, pending, older or incompatible', () => {
    expect(entryState(repositoryEntry())).toBe('new');
    expect(entryState(repositoryEntry({ installedVersion: '1.9.0' }))).toBe('update');
    expect(entryState(repositoryEntry({ installedVersion: '2.0.0' }))).toBe('installed');
    expect(entryState(repositoryEntry({ installedVersion: '1.0.0', pendingVersion: '2.0.0' }))).toBe('pending');
    expect(entryState(repositoryEntry({ installedVersion: '2.1.0' }))).toBe('older');
    expect(entryState(repositoryEntry({ installedVersion: '1.0.0', compatible: false, incompatibleReason: 'contract' }))).toBe('incompatible');
  });
});
