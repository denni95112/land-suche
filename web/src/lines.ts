import type { Line, Ride } from './api';

export const KINDS: Record<string, string> = { bus: 'Bus', tram: 'Tram', underground: 'U-Bahn', train: 'Zug', longDistance: 'Fernzug', ferry: 'Fähre', other: 'Linie' };
export const isRail = (line: Line) => !['bus', 'ferry', 'other'].includes(line.vehicle);
/** Trains lead farther and somebody can be asked there */
export const rank = (line: Line) => ({ longDistance: 0, train: 1, ferry: 2 } as Record<string, number>)[line.vehicle] ?? 3;
export const nameOf = (line: Line) => `${line.to}${line.via ? ` über ${line.via}` : ''}`;
/** Which ride is shown? The one that was tapped, otherwise one that still runs, otherwise the first one */
export const rideOf = (line: Line, id: number): Ride => line.rides.find(ride => ride.id === id) ?? line.rides.find(ride => ride.state === 'running') ?? line.rides[0]!;
/** Its stops with their times */
export const stopsOf = (line: Line, ride: Ride, now: number) => line.ways[ride.way]!.map((stop, i) => ({ ...stop, time: ride.start + stop.minute * 60, isReached: i > 0 && ride.start + stop.minute * 60 <= now }));
/** For the map: trains in which somebody can be sitting right now, then everything else that runs, then the nearest stops. The text for the control centre has the same order */
export const byWeight = (lines: Line[]) => [...lines].sort((a, b) => Number(b.isRunning) - Number(a.isRunning) || (a.isRunning ? rank(a) - rank(b) : 0));
