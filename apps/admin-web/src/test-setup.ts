import "@testing-library/jest-dom/vitest";
import { afterEach, beforeEach } from "vitest";
import { cleanup } from "@testing-library/react";

afterEach(() => cleanup());

// The first-visit welcome tour is tested on its own; other tests start as a returning user.
beforeEach(() => window.localStorage.setItem("healthos.tour.v1", "done"));
