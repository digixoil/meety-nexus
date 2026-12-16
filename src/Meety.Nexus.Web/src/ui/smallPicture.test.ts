import { middle } from './smallPicture';

test('the middle of a picture is the largest square in it', () => {
  expect(middle(400, 300)).toEqual({ x: 50, y: 0, length: 300 });
  expect(middle(300, 400)).toEqual({ x: 0, y: 50, length: 300 });
  expect(middle(256, 256)).toEqual({ x: 0, y: 0, length: 256 });
});
