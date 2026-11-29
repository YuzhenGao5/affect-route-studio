"""Convert the authors' Naturalistic Sound Dataset MATLAB means to the local CSV."""

import argparse
import csv
from hashlib import sha256
import io
from pathlib import Path
import tempfile

from scipy.io import loadmat

if __package__:
    from .prepare_naturalistic_foreground import canonical_id
else:
    from prepare_naturalistic_foreground import canonical_id


def rating_csv(analysis_dir):
    order = loadmat(analysis_dir / "Data" / "File_Order.mat", squeeze_me=True)["audioNames"]
    means = loadmat(analysis_dir / "Results" / "Ratings_Results.mat", squeeze_me=True)
    columns = [means[key].tolist() for key in ("meane", "meana", "meanr")]
    buffer = io.StringIO(newline="")
    writer = csv.writer(buffer, lineterminator="\r\n")
    writer.writerow(("sound_id", "valence_mean_0_10", "startlingness_mean_0_10", "recognition_mean_0_10"))
    for name, valence, startlingness, recognition in zip(order.tolist(), *columns, strict=True):
        sound = canonical_id(name)
        writer.writerow((f"{sound[:2]}{int(sound[2:]):02d}", valence, startlingness, recognition))
    return buffer.getvalue().encode("utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--analysis-dir", type=Path, required=True, help="Extracted author analysis directory")
    parser.add_argument("--output", type=Path, help="Optional output CSV to verify the export independently")
    args = parser.parse_args()
    output = args.output or args.analysis_dir / "Author_Rating_Means.csv"
    try:
        data = rating_csv(args.analysis_dir)
        if output.exists():
            if output.read_bytes() != data:
                raise ValueError(f"The existing file differs from the authors' data: {output}. Use --output to compare.")
        else:
            output.parent.mkdir(parents=True, exist_ok=True)
            with tempfile.TemporaryDirectory(dir=output.parent) as staging:
                temporary = Path(staging) / output.name
                temporary.write_bytes(data)
                temporary.replace(output)
    except (OSError, ValueError, KeyError) as error:
        parser.error(str(error))
    print(f"{sha256(data).hexdigest()}  {output.resolve()}")


if __name__ == "__main__":
    main()
