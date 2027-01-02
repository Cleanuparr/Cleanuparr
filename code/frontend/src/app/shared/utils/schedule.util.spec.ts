import { ScheduleUnit } from '@shared/models/enums';
import {
  cronForAdvancedMode,
  generateCronExpression,
  parseCronToJobSchedule,
  resolveSchedule,
  ScheduleFields,
  ScheduleOptions,
} from './schedule.util';

describe('schedule.util', () => {
  it('round-trips every offered schedule option', () => {
    for (const type of Object.keys(ScheduleOptions) as ScheduleUnit[]) {
      for (const every of ScheduleOptions[type]) {
        const cron = generateCronExpression({ every, type });

        expect(parseCronToJobSchedule(cron)).toEqual({ every, type });
      }
    }
  });

  it('parses the */n form identically to the generated 0/n form', () => {
    expect(parseCronToJobSchedule('*/30 * * ? * * *')).toEqual({
      every: 30,
      type: ScheduleUnit.Seconds,
    });
    expect(parseCronToJobSchedule('0 */15 * ? * * *')).toEqual({
      every: 15,
      type: ScheduleUnit.Minutes,
    });
    expect(parseCronToJobSchedule('0 0 */6 ? * * *')).toEqual({
      every: 6,
      type: ScheduleUnit.Hours,
    });
  });

  it('accepts 6-part and 7-part expressions and rejects other lengths', () => {
    expect(parseCronToJobSchedule('0 0/5 * ? * *')).toEqual({
      every: 5,
      type: ScheduleUnit.Minutes,
    });
    expect(parseCronToJobSchedule('0 0/5 * ? * * *')).toEqual({
      every: 5,
      type: ScheduleUnit.Minutes,
    });
    expect(parseCronToJobSchedule('0 0/5 * ? *')).toBeUndefined();
    expect(parseCronToJobSchedule('0 0/5 * ? * * * *')).toBeUndefined();
  });

  it('reads a cron with a wildcard hour as every hour', () => {
    const hourly = { every: 1, type: ScheduleUnit.Hours };

    expect(parseCronToJobSchedule('0 0 * * * ?')).toEqual(hourly);
    expect(parseCronToJobSchedule('0 0 * ? * * *')).toEqual(hourly);
    expect(parseCronToJobSchedule('0 30 * ? * * *')).toBeUndefined();
  });

  it('rejects out-of-range intervals', () => {
    expect(parseCronToJobSchedule('0/0 * * ? * * *')).toBeUndefined();
    expect(parseCronToJobSchedule('0/60 * * ? * * *')).toBeUndefined();
    expect(parseCronToJobSchedule('0 0/60 * ? * * *')).toBeUndefined();
    expect(parseCronToJobSchedule('0 0 0/24 ? * * *')).toBeUndefined();
  });

  it('rejects non-numeric intervals', () => {
    expect(parseCronToJobSchedule('0/abc * * ? * * *')).toBeUndefined();
    expect(parseCronToJobSchedule('0 0/abc * ? * * *')).toBeUndefined();
  });

  it('rejects expressions that match no supported pattern', () => {
    expect(parseCronToJobSchedule('0 30 4 ? * * *')).toBeUndefined();
    expect(parseCronToJobSchedule('')).toBeUndefined();
  });

  it('falls back to the minutes template for an unknown unit', () => {
    expect(generateCronExpression({ every: 5, type: 'Days' as ScheduleUnit })).toBe(
      '0 0/5 * ? * * *',
    );
  });
});

describe('resolveSchedule', () => {
  const FALLBACK = { every: 5, type: ScheduleUnit.Minutes };

  it('keeps an interval that the options offer', () => {
    expect(resolveSchedule('0 0/15 * ? * * *', ScheduleOptions, FALLBACK)).toEqual({
      every: 15,
      type: ScheduleUnit.Minutes,
    });
  });

  it('snaps an interval the options do not offer to the first one', () => {
    expect(resolveSchedule('0 0/7 * ? * * *', ScheduleOptions, FALLBACK)).toEqual({
      every: 1,
      type: ScheduleUnit.Minutes,
    });
  });

  it('falls back when the cron cannot be parsed', () => {
    expect(resolveSchedule('not a cron', ScheduleOptions, FALLBACK)).toEqual(FALLBACK);
  });

  it('snaps against the unit the cron actually resolved to', () => {
    expect(resolveSchedule('0 0 0/5 ? * * *', ScheduleOptions, FALLBACK)).toEqual({
      every: 1,
      type: ScheduleUnit.Hours,
    });
  });
});

describe('cronForAdvancedMode', () => {
  const SAVED: ScheduleFields = {
    useAdvancedScheduling: false,
    cronExpression: '0 0 9 ? * * *',
    scheduleEvery: 5,
    scheduleUnit: ScheduleUnit.Minutes,
  };

  it('keeps the saved cron while the basic fields still match the saved ones', () => {
    expect(cronForAdvancedMode({ ...SAVED }, SAVED)).toBe('0 0 9 ? * * *');
  });

  it('follows a changed interval or unit when the cron is still the saved one', () => {
    expect(cronForAdvancedMode({ ...SAVED, scheduleEvery: 10 }, SAVED)).toBe('0 0/10 * ? * * *');
    expect(cronForAdvancedMode({ ...SAVED, scheduleEvery: 2, scheduleUnit: ScheduleUnit.Hours }, SAVED)).toBe(
      '0 0 0/2 ? * * *',
    );
  });

  it('keeps a typed cron that no basic schedule can express', () => {
    expect(cronForAdvancedMode({ ...SAVED, cronExpression: '0 30 4 ? * * *', scheduleEvery: 10 }, SAVED)).toBe(
      '0 30 4 ? * * *',
    );
  });

  it('replaces an outdated interval that came from an earlier switch', () => {
    expect(cronForAdvancedMode({ ...SAVED, cronExpression: '0 0/10 * ? * * *', scheduleEvery: 15 }, SAVED)).toBe(
      '0 0/15 * ? * * *',
    );
  });
});
