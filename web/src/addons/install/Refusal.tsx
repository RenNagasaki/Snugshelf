import { problemDetail } from '../../api/problem';
import { ErrorText } from '../../ui/forms';

/** A refusal: the translated `errors.<code>` and below it the server `detail` (reason, counts) when there is one. */
export function Refusal({ error }: { readonly error: unknown }) {
  const detail = problemDetail(error);
  return (
    <>
      <ErrorText error={error} />
      {detail !== undefined && detail !== '' && <p className="addon-detail">{detail}</p>}
    </>
  );
}
