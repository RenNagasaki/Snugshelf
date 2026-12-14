import { configure } from '@testing-library/react';

// CI runners are shared and slower than a workstation; the 1 s default made findBy* queries flaky there.
configure({ asyncUtilTimeout: 5000 });
