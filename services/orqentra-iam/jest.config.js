/** @type {import('jest').Config} */
module.exports = {
  preset: 'ts-jest',
  testEnvironment: 'node',
  rootDir: '.',
  testMatch: ['<rootDir>/test/**/*.spec.ts'],
  transform: {
    '^.+\\.tsx?$': [
      'ts-jest',
      {
        tsconfig: {
          module: 'CommonJS',
          paths: {
            '@orqentra/shared-config': ['../../packages/shared-config/src/index.ts'],
            '@orqentra/shared-types': ['../../packages/shared-types/src/index.ts'],
            '@orqentra/shared-events': ['../../packages/shared-events/src/index.ts'],
            '@orqentra/shared-logger': ['../../packages/shared-logger/src/index.ts'],
          },
        },
      },
    ],
  },
  moduleNameMapper: {
    '^(\\.{1,2}/.*)\\.js$': '$1',
    '^@orqentra/shared-config$': '<rootDir>/../../packages/shared-config/src/index.ts',
    '^@orqentra/shared-types$': '<rootDir>/../../packages/shared-types/src/index.ts',
    '^@orqentra/shared-events$': '<rootDir>/../../packages/shared-events/src/index.ts',
    '^@orqentra/shared-logger$': '<rootDir>/../../packages/shared-logger/src/index.ts',
  },
  collectCoverageFrom: ['src/**/*.ts'],
};
