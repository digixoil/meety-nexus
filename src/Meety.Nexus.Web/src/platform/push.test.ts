import { bytesOf, isAppleMobile, keyOf } from './push';

test('keys go to the browser as bytes and come back as the same text', () => {
  const key =
    'BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM';
  const bytes = bytesOf(key);
  expect(bytes).toHaveLength(65);
  expect(keyOf(bytes.buffer)).toBe(key);
  expect(keyOf(null)).toBeNull();
});

test.each([
  ['Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) Version/26.0 Safari/604.1', 5, true],
  ['Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Version/26.0 Safari/605.1.15', 5, true],
  ['Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Version/26.0 Safari/605.1.15', 0, false],
  ['Mozilla/5.0 (Linux; Android 16) Chrome/148.0 Mobile Safari/537.36', 5, false],
])('knows whether %s is an iPhone or iPad', (userAgent, maxTouchPoints, apple) => {
  expect(isAppleMobile({ userAgent, maxTouchPoints })).toBe(apple);
});
