import { ApiError } from '../app';

const side = 256;
/** What the server accepts. */
const longest = 64 * 1024;

/**
 * The middle of a picture, small enough for the server. Encoding it again also leaves out what a
 * photo tells besides its points, such as the place where it was taken.
 */
export async function smallPicture(file: Blob): Promise<Blob> {
  const picture = await createImageBitmap(file).catch(() => {
    throw notUsable();
  });
  try {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = side;
    const context = canvas.getContext('2d');
    if (!context) {
      throw notUsable();
    }
    // For pictures that let something through: JPEG has no transparency.
    context.fillStyle = '#fff';
    context.fillRect(0, 0, side, side);
    context.imageSmoothingQuality = 'high';
    const { x, y, length } = middle(picture.width, picture.height);
    context.drawImage(picture, x, y, length, length, 0, 0, side, side);
    for (const quality of [0.9, 0.75, 0.5]) {
      const small = await new Promise<Blob | null>((done) =>
        canvas.toBlob(done, 'image/jpeg', quality),
      );
      if (small && small.size <= longest) {
        return small;
      }
    }
    throw notUsable();
  } finally {
    picture.close();
  }
}

/** The largest square in the middle. */
export const middle = (width: number, height: number) => {
  const length = Math.min(width, height);
  return { x: (width - length) / 2, y: (height - length) / 2, length };
};

const notUsable = () => new ApiError(400, 'urn:meety-nexus:invalid-picture');
